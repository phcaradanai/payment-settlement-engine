import { useState } from 'react';
import { get, post, type Case, type ImportResult, type Statement, type StatementImport } from '../api';
import { useShared } from '../shared';
import { useFocus } from '../stage';
import { Choice, Empty, Item, Items, Link, Load, ReasonForm, Say, Spine, View, money, short, time, useAction, useFilter, useLive, useRole, words, type Slice } from '../ui';

const explain: Record<string, string> = {
  MISSING_INTERNAL: 'The provider lists something we have no record of', MISSING_PROVIDER: 'We confirmed this, but the provider did not list it', DUPLICATE: 'The provider listed this more than once',
  AMOUNT_MISMATCH: 'The amounts differ', CURRENCY_MISMATCH: 'The currencies differ', FEE_MISMATCH: 'The provider charged a fee we did not agree to', UNRESOLVED_STATUS: 'The provider is done, our side is not',
};
const corrections: Record<string, string> = { PROPOSED: 'A correction for this waits for approval.', POSTED: 'A correction for this was approved and posted.', REJECTED: 'A correction for this was rejected.' };
type Facts = Record<string, string | number>;

const title = (c: Case) => (c.kind === 'UNRESOLVED_STATUS' && c.expected?.includes('"capture"') ? 'A refund of a payment that no statement has confirmed' : explain[c.kind]);

/** What one side says, as a slice of the spine: an amount where there is one, otherwise the words. `silent` is used when the record has none. */
function said(json: string | null, silent: string): Slice[] {
  const f = JSON.parse(json ?? 'null') as Facts | null;
  if (!f) return silent ? [{ key: 'silent', amount: null, label: silent }] : [];
  if (f.capture !== undefined) return [{ key: 'capture', amount: null, label: silent }];
  const text = f.reason ?? f.status;
  if (text !== undefined) return [{ key: 'text', amount: null, label: words(String(text)) }];
  if (f.fee_minor !== undefined) return [{ key: 'fee', amount: Number(f.fee_minor), label: 'Fee' }];
  if (f.gross_minor === undefined) return [{ key: 'currency', amount: null, label: f.currency }];
  const netDiffers = f.net_minor !== undefined && f.net_minor !== f.gross_minor;
  return [{ key: 'amount', amount: Number(netDiffers ? f.net_minor : f.gross_minor), label: netDiffers ? 'Net amount' : 'Amount' }];
}

export function ReconciliationPage() {
  const operator = useRole('operator');
  const [show, setShow] = useFilter('show', 'open');
  const [one, setOne] = useFilter('case');
  const cases = useLive(() => get<Case[]>(`/v1/admin/reconciliation/cases?limit=200${show === 'all' ? '' : `&status=${show.toUpperCase()}`}${one && `&id=${one}`}`), [show, one], 4000, true);
  const imports = useLive(() => get<StatementImport[]>('/v1/admin/reconciliation/imports'), [], 5000);
  const refresh = () => { void cases.refresh(); void imports.refresh(); };
  const { accounts, summary } = useShared();
  useFocus('provider', 'bank');
  const open = summary.data?.open_cases, due = accounts.data?.find(a => a.type === 'PROVIDER_CLEARING')?.balance_minor;
  return (
    <>
      <div className="panel ledger">
      <Say title="Reconciliation">
        {open !== undefined && (open === 0 ? 'Nothing is in dispute.' : `${open === 1 ? 'One case needs' : `${open} cases need`} someone to look into ${open === 1 ? 'it' : 'them'}.`)} {due === 0 && 'Everything we expect from the provider has arrived.'}{!!due && <><strong className="figure">{money(Math.abs(due))}</strong> baht {due < 0 ? 'more than we expect has arrived from the provider.' : 'has not arrived from the provider yet.'}</>}
      </Say>
      {operator && <Import onDone={refresh} />}
      <section aria-labelledby="cases">
        <h2 id="cases">Cases</h2>
        <Choice label="Cases to show" value={show} onChange={setShow} options={[['open', 'Open'], ['resolved', 'Resolved'], ['all', 'All']]} />
        {one && <p className="row"><span>Only one case is shown.</span><button className="link" onClick={() => setOne('')}>Show the others</button></p>}
        <Load state={cases}>
          {cases.data?.length === 0 ? <Empty>{show === 'open' && !one ? 'No open cases. Our records and the provider agree.' : 'No cases.'}</Empty> : (
            <div className="journals cases">
              <div className="sides" aria-hidden="true"><span>Our records</span><span>Provider statement</span></div>
              <ol>
                {cases.data?.map(c => (
                  <li key={c.id}>
                    <div className="head"><strong>{title(c)}</strong><time dateTime={c.created_at}>{time(c.created_at)}</time>{c.intent_id && <Link to={`/payments/${c.intent_id}`}>Open payment</Link>}<span className="ref" title={c.provider_ref}>{short(c.provider_ref)}</span></div>
                    <Spine left={said(c.expected, c.kind === 'DUPLICATE' ? 'Counted once already' : c.kind === 'UNRESOLVED_STATUS' ? 'Payment not confirmed yet' : '')} right={said(c.actual, c.kind === 'UNRESOLVED_STATUS' ? 'Refund listed' : '')} leftTitle="Our records" rightTitle="Provider statement" />
                    {c.line_status === 'MATCHED' && <p className="caption">This line has matched since then.</p>}
                    {c.correction_status && <p className="caption">{corrections[c.correction_status]}{c.correction_status === 'POSTED' && c.received && ' Its money now counts as received.'}</p>}
                    {c.status === 'RESOLVED' ? <p className="caption">Resolved by {c.resolved_by}: {c.resolution}</p> : operator && <div className="row decide">{c.correction_status !== 'PROPOSED' && c.correction_status !== 'POSTED' && <Link to={`/ledger?case=${c.id}#corrections`}>Propose a correction</Link>}<ReasonForm label="Resolve" onDone={refresh} action={async reason => { await post(`/v1/admin/reconciliation/cases/${c.id}/resolve`, { reason }); }} /></div>}
                  </li>
                ))}
              </ol>
            </div>
          )}
        </Load>
        {(cases.data?.length ?? 0) >= 200 && <p className="caption">The newest 200 are shown.</p>}
        <p className="caption">Resolving a case records why. It never books or moves money. A payment whose money arrived without a matching line needs a correction, or it is never paid out.</p>
      </section>
      <section aria-labelledby="imports">
        <h2 id="imports">Imported statements</h2>
        <Load state={imports}>
          {imports.data?.length === 0 ? <Empty>No statement has been imported yet.</Empty> : (
            <Items label="Imported statements">
              {imports.data?.map(i => <Item key={i.id} mark={i.exception_count > 0 ? 'bad' : 'done'} name={time(i.received_at)} note={<span title={i.checksum}>From {i.source}, imported by {i.imported_by}, SHA-256 {i.checksum.slice(0, 12)}</span>} end={<><span className="amount">{i.matched_count} of {i.line_count}</span><span className="caption">{i.exception_count === 0 ? 'lines matched' : `matched, ${i.exception_count === 1 ? 'one exception' : `${i.exception_count} exceptions`}`}</span></>} />)}
            </Items>
          )}
        </Load>
      </section>
      </div>
      <View />
    </>
  );
}

function Import({ onDone }: { onDone: () => void }) {
  const [draft, setDraft] = useState<{ name: string; csv: string; coverage: string }>();
  const [errors, setErrors] = useState('0');
  const { busy, run, note } = useAction();
  const fetchStatement = () => run(async () => {
    const s = await post<Statement>('/v1/sandbox/provider-statement', { errors: Number(errors), seed: Date.now() % 100_000 });
    if (s.lines === 0) return 'The provider sent an empty statement. Capture a payment first.';
    setDraft({ name: `${s.batch_ref}.csv`, csv: s.csv, coverage: s.coverage_through });
    return `${s.lines} lines received. Check them, then import.`;
  });
  const importDraft = () => run(async () => {
    const r = await post<ImportResult>('/v1/admin/reconciliation/import', { source: 'mock', csv: draft!.csv, coverage_through: draft!.coverage });
    setDraft(undefined);
    onDone();
    return r.duplicate ? 'This exact file was imported before. Nothing changed.' : `${r.matched} of ${r.lines} lines matched. ${r.cases_opened} new cases.`;
  });
  return (
    <section aria-labelledby="import">
      <h2 id="import">Import a provider statement</h2>
      <div className="fields">
        <label>From the simulated provider<select value={errors} onChange={e => setErrors(e.target.value)}><option value="0">a correct statement</option><option value="6">a statement with 6 mistakes</option><option value="12">a statement with 12 mistakes</option></select></label>
        <button className="half" disabled={busy} onClick={() => void fetchStatement()}>Get statement</button>
        <label>Or a CSV file<input type="file" accept=".csv,text/csv" onChange={e => { const f = e.target.files?.[0]; if (f) void f.text().then(csv => setDraft({ name: f.name, csv, coverage: '' })); }} /></label>
        <button className="plain half" disabled={busy} onClick={() => void run(async () => { const r = await post<ImportResult>('/v1/admin/reconciliation/rerun', { source: 'mock' }); onDone(); return `Looked again. ${r.matched} lines matched, ${r.cases_opened} new or changed cases.`; })}>Match open lines again</button>
      </div>
      {draft && (
        <div className="draft">
          <div className="title"><h3>{draft.name}</h3><div className="row"><button disabled={busy || !draft.coverage} onClick={() => void importDraft()}>Import statement</button><button className="plain" onClick={() => setDraft(undefined)}>Discard</button></div></div>
          <pre tabIndex={0} aria-label="Statement contents">{draft.csv.split('\n').slice(0, 12).join('\n')}{draft.csv.split('\n').length > 13 && `\n(${draft.csv.split('\n').length - 13} more lines)`}</pre>
          <label className="inline">Complete up to<input type="datetime-local" step="1" required value={toLocal(draft.coverage)} onChange={e => setDraft({ ...draft, coverage: e.target.value && new Date(e.target.value).toISOString() })} /></label>
          <p className="caption">{draft.coverage ? '' : 'The file does not say this, so ask the provider. '}Whatever we confirmed before this time and the file does not list becomes a case.</p>
        </div>
      )}
      {note}
      {!draft && <p className="caption">Captures that the provider confirms become ready to pay out. Everything else becomes a case.</p>}
    </section>
  );
}
const toLocal = (iso: string) => { if (!iso) return ''; const d = new Date(iso); return new Date(d.getTime() - d.getTimezoneOffset() * 60_000).toISOString().slice(0, 19); };
