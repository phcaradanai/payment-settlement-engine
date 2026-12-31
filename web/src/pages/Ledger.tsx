import { useEffect, useState } from 'react';
import { get, post, type Account, type Adjustment, type Case, type Entry, type Journal } from '../api';
import { useShared } from '../shared';
import { keyOf, setStage, useFocus } from '../stage';
import { Empty, Link, Load, Spine, Status, Table, accountName, clock, money, parseMoney, short, time, useAction, useArrival, useFilter, useLive, useMore, useRole, words } from '../ui';
import { Journals } from './Journals';
import { Replay, type Then } from './Replay';

const purposes = ['CAPTURE', 'REFUND', 'PROVIDER_SETTLEMENT', 'PAYOUT', 'ADJUSTMENT'];

export function LedgerPage({ account }: { account?: string }) {
  const [purpose, setPurpose] = useFilter('kind');
  const [limit, more] = useMore(60);
  const { accounts, status, adjustments } = useShared();
  const [then, setThen] = useState<Then>();
  const journals = useLive(() => get<Journal[]>(`/v1/admin/ledger/journals?limit=${limit}${purpose && `&purpose=${purpose}`}`), [purpose, limit], 3000, true);
  const selected = accounts.data?.find(a => a.id === account);
  useFocus(selected && keyOf(selected));
  // Someone who can decide sees what waits for a decision before anything else.
  const urgent = useRole('approver') && !!adjustments.data?.some(a => a.status === 'PROPOSED');
  // Said only while the checks say so. The bar at the top names what is wrong.
  const failed = status.data?.checks.filter(c => c.violations > 0).length ?? 0, level = !!status.data && !status.error && failed === 0;
  const balance = (type: string) => accounts.data?.find(a => a.type === type)?.balance_minor ?? 0, bank = balance('BANK_CLEARING'), due = balance('PROVIDER_CLEARING');
  const corrections = <Adjustments accounts={accounts.data ?? []} above={!!account || urgent || journals.data !== undefined} />;
  return (
    <div className="board">
      <div className="say"><h1>Ledger</h1>{then ? <p>Looking back. The accounts are shown as they stood then, not as they are today.</p> : accounts.data && <p><strong className="figure">{money(bank)}</strong> baht in our bank{due > 0 && <>, <strong className="figure">{money(due)}</strong> still with the card provider</>}.{level && ' All of it belongs to someone.'}</p>}</div>
      <div className="view">
        <div className="open" data-view aria-hidden="true" />
        <Replay onStand={setThen}>
          {status.data && !status.error && <dl className="totals" title="Everything ever posted">
            <div><dt>Debits</dt><dd>{money(status.data.debit_minor)}</dd></div><div><dt>Credits</dt><dd>{money(status.data.credit_minor)}</dd></div>
            <p>{failed === 0 ? `${status.data.checks.length} checks passed at` : `${failed} of ${status.data.checks.length} checks failed at`} {clock(status.data.checked_at)}</p>
          </dl>}
        </Replay>
      </div>
      <div className="sheet">
        {account ? <AccountEntries key={account} id={account} name={selected ? accountName(selected.code, selected.merchant_name) : 'Account'} /> : (
          <>
            {urgent && corrections}
            <section aria-labelledby="accounts">
              <div className="title"><h2 id="accounts">Accounts</h2>{then && <span className="caption">{then.when}</span>}</div>
              <Load state={accounts}><Balances accounts={then?.accounts ?? accounts.data ?? []} most={then?.widest} /></Load>
            </section>
            <section aria-labelledby="journals">
              <div className="title"><h2 id="journals">Journals</h2>
                <label className="inline">Show<select value={purpose} onChange={e => setPurpose(e.target.value)}><option value="">everything</option>{purposes.map(p => <option key={p} value={p}>{words(p)}</option>)}</select></label>
              </div>
              <Load state={journals}><Journals rows={journals.data ?? []} />{more(journals.data?.length, 'Open an account or a payment to see older ones.')}</Load>
            </section>
          </>
        )}
        {(account || !urgent) && corrections}
      </div>
    </div>
  );
}

/** Every account on the side it really stands on. A merchant who owes us money moves to the left. */
function Balances({ accounts, most }: { accounts: Account[]; most?: number }) {
  const side = (sign: 1 | -1) => accounts.filter(a => { const n = a.debit_minor - a.credit_minor; return n === 0 ? (a.normal_side === 'D') === (sign === 1) : Math.sign(n) === sign; })
    .map(a => ({ key: a.id, amount: Math.abs(a.debit_minor - a.credit_minor), onPoint: (over: boolean) => setStage({ point: over ? keyOf(a) : '' }), label: <Link to={`/ledger/${a.id}`}>{sign === 1 && a.merchant_name ? `Owed by ${a.merchant_name}` : accountName(a.code, a.merchant_name)}</Link> }));
  useEffect(() => () => setStage({ point: '' }), []);
  return (
    <div className="balances">
      <div className="sides" aria-hidden="true"><span>What we hold</span><span>Whom it belongs to</span></div>
      <Spine left={side(1)} right={side(-1)} leftTitle="What we hold" rightTitle="Whom it belongs to" most={most} />
      {accounts.length === 500 && <p className="caption">The first 500 accounts are shown.</p>}
    </div>
  );
}

function AccountEntries({ id, name }: { id: string; name: string }) {
  const [limit, more] = useMore(60);
  const state = useLive(() => get<{ account: Account; entries: Entry[] }>(`/v1/admin/ledger/accounts/${id}?limit=${limit}`), [id, limit], 3000, true);
  return (
    <section aria-labelledby="entries">
      <div className="title"><h2 id="entries">{name}</h2><Link to="/ledger">All journals</Link></div>
      <Load state={state}>
        {state.data?.entries.length === 0 ? <Empty>Nothing has been posted to this account yet.</Empty> : (
          <Table label={`Entries of ${name}`} minor={[5]} head={['When', 'Event', ['Debit', 'num'], ['Credit', 'num'], ['Balance', 'num'], '']}>
            {state.data?.entries.map(e => (
              <tr key={e.id}>
                <td>{time(e.created_at)}</td><td>{words(e.purpose)}{e.prepared_by && <span className="by">{e.prepared_by}, approved by {e.approved_by}{e.reason && `: ${e.reason}`}</span>}</td>
                <td className="num">{e.side === 'D' && <span className="debit">{money(e.amount_minor)}</span>}</td><td className="num">{e.side === 'C' && <span className="credit">{money(e.amount_minor)}</span>}</td><td className="num">{money(e.balance_after_minor)}</td>
                <td>{e.payment_intent_id && <Link to={`/payments/${e.payment_intent_id}`}>Payment</Link>}{e.settlement_batch_id && <Link to={`/settlement/${e.settlement_batch_id}`}>Settlement</Link>}</td>
              </tr>
            ))}
          </Table>
        )}
        {more(state.data?.entries.length)}
      </Load>
    </section>
  );
}

interface Line { account_id: string; side: string; amount_minor: number }

/** What the provider really moved, according to its line. Without one, the amount we expect. */
function moved(c: Case): number {
  const line = JSON.parse(c.actual ?? 'null') as { net_minor?: number; fee_minor?: number } | null;
  return line?.net_minor ?? c.amount_minor! - (line?.fee_minor ?? 0);
}

/** The usual correction for a case: the money of one payment did arrive, or part of it did, and no line will ever match it. */
function Received({ cause, accounts, busy, propose, other, name }: { cause: Case; accounts: Account[]; busy: boolean; propose: (reason: string, lines: Line[]) => Promise<void>; other: () => void; name: (id: string) => string }) {
  const [amount, setAmount] = useState((moved(cause) / 100).toFixed(2));
  const [reason, setReason] = useState('');
  const id = (type: string) => accounts.find(a => a.code.startsWith(type))?.id ?? '';
  const full = cause.amount_minor!;
  const real = parseMoney(amount) ?? 0;
  const refund = cause.operation === 'REFUND';
  // A payment credits provider clearing and debits the bank. A refund is the mirror image. The difference is ours to bear or to keep.
  const into = (account: string, debit: number): Line => ({ account_id: account, side: (debit > 0) === refund ? 'C' : 'D', amount_minor: Math.abs(debit) });
  const lines = [into(id('bank_clearing'), real), into(id('fee_revenue'), full - real), into(id('provider_clearing'), -full)].filter(l => l.amount_minor > 0);
  return (
    <form className="fields" onSubmit={e => { e.preventDefault(); void propose(reason, lines); }}>
      <label>{refund ? 'Taken back by the provider, in baht' : 'Arrived in the bank, in baht'}<input inputMode="decimal" required value={amount} onChange={e => setAmount(e.target.value)} /></label>
      <label className="wide">Reason<input required minLength={10} value={reason} onChange={e => setReason(e.target.value)} /></label>
      <button disabled={busy || accounts.length === 0}>Propose correction</button>
      <button type="button" className="plain" onClick={other}>Book something else</button>
      <div className="wide caption">
        <p>Look at the bank account first. This books the {refund ? 'refund' : 'payment'} as received in full, and the difference goes to our fees.</p>
        {lines.map(l => <div key={l.account_id} className={l.side === 'D' ? 'debit' : 'credit'}>{l.side === 'D' ? 'Debit' : 'Credit'} {name(l.account_id)} {money(l.amount_minor)}</div>)}
      </div>
    </form>
  );
}

/** `above` says that the list above has its rows. Until then a link to this section would arrive too early and be pushed out of view. */
function Adjustments({ accounts, above }: { accounts: Account[]; above: boolean }) {
  const propose = useRole('operator');
  const decide = useRole('approver');
  const list = useShared().adjustments;
  const [caseId, setCase] = useFilter('case');
  const cause = useLive(async () => (caseId ? (await get<Case[]>(`/v1/admin/reconciliation/cases?id=${caseId}`))[0] ?? null : null), [caseId], 60_000).data;
  useArrival(above && list.data !== undefined && accounts.length > 0);
  const [form, setForm] = useState({ debit: '', credit: '', amount: '', reason: '' });
  const [other, setOther] = useState(false);
  const { busy, run, note } = useAction();
  const name = (id: string) => { const a = accounts.find(x => x.id === id); return a ? accountName(a.code, a.merchant_name) : 'Unknown account'; };
  const receives = (a: Adjustment) => (JSON.parse(a.postings) as Line[]).some(p => accounts.find(x => x.id === p.account_id)?.type === 'PROVIDER_CLEARING');
  const send = async (reason: string, postings: Line[]) => {
    await post('/v1/admin/ledger/adjustments', { reason, case_id: cause?.id ?? null, postings });
    setForm({ debit: '', credit: '', amount: '', reason: '' });
    setOther(false);
    setCase('');
    await list.refresh();
    return 'Correction proposed. Someone else has to approve it.';
  };
  const submit = () => run(async () => {
    const amount = parseMoney(form.amount);
    if (!amount) throw new Error('Enter an amount such as 12.50.');
    if (form.debit === form.credit) throw new Error('Choose two different accounts.');
    return send(form.reason, [{ account_id: form.debit, side: 'D', amount_minor: amount }, { account_id: form.credit, side: 'C', amount_minor: amount }]);
  });
  const receivable = !!cause && cause.amount_minor !== null && !cause.received && !other;
  const pick = (field: 'debit' | 'credit', label: string) => (
    <label>{label}<select required value={form[field]} onChange={e => setForm({ ...form, [field]: e.target.value })}><option value="">Choose an account</option>{accounts.map(a => <option key={a.id} value={a.id}>{accountName(a.code, a.merchant_name)}</option>)}</select></label>
  );
  return (
    <section aria-labelledby="corrections">
      <h2 id="corrections">Corrections</h2>
      <p>Posted journals never change. A mistake is corrected with a new journal that one person proposes and another approves.</p>
      {propose && cause && <p className="row"><span>For the case about <strong>{short(cause.provider_ref)}</strong>: {words(cause.kind).toLowerCase()}.</span><button className="link" onClick={() => setCase('')}>Not for a case</button></p>}
      {propose && receivable && <Received key={cause.id} cause={cause} accounts={accounts} busy={busy} propose={(reason, lines) => run(() => send(reason, lines))} other={() => setOther(true)} name={name} />}
      {propose && !receivable && (
        <form className="fields" onSubmit={e => { e.preventDefault(); void submit(); }}>
          {pick('debit', 'Debit')}{pick('credit', 'Credit')}
          <label>Amount in baht<input inputMode="decimal" required value={form.amount} onChange={e => setForm({ ...form, amount: e.target.value })} /></label>
          <label className="wide">Reason<input required minLength={10} value={form.reason} onChange={e => setForm({ ...form, reason: e.target.value })} /></label>
          <button disabled={busy}>Propose correction</button>
        </form>
      )}
      {note}
      {(list.data?.length ?? 0) > 0 && (
        <Table label="Corrections" minor={[1]} head={['Proposed', 'Correction', 'Reason', 'State', '']}>
          {list.data!.map(a => (
            <tr key={a.id}>
              <td>{time(a.created_at)}<span className="by">{a.created_by}{a.decided_by && `, decided by ${a.decided_by}`}</span></td>
              <td className="lines">{(JSON.parse(a.postings) as Line[]).map((p, i) => <div key={i} className={p.side === 'D' ? 'debit' : 'credit'}>{p.side === 'D' ? 'Debit' : 'Credit'} {name(p.account_id)} {money(p.amount_minor)}</div>)}</td>
              <td>{a.reason}{a.case_id && <> <Link to={`/reconciliation?case=${a.case_id}&show=all`}>Case</Link></>}</td><td><Status value={a.status} /></td>
              <td>{decide && a.status === 'PROPOSED' && receives(a) && <p className="caption">Look at the bank account first. Money booked as received cannot be marked back.</p>}
                {decide && a.status === 'PROPOSED' && <div className="row"><button disabled={busy} onClick={() => void run(async () => { await post(`/v1/admin/ledger/adjustments/${a.id}/approve`); await list.refresh(); return 'Correction approved and posted.'; })}>Approve</button><button className="plain" disabled={busy} onClick={() => void run(async () => { await post(`/v1/admin/ledger/adjustments/${a.id}/reject`); await list.refresh(); return 'Correction rejected.'; })}>Reject</button></div>}</td>
            </tr>
          ))}
        </Table>
      )}
    </section>
  );
}
