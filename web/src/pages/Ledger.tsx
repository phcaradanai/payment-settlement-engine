import { useEffect, useState } from 'react';
import { get, post, type Account, type Adjustment, type Case, type Entry, type Journal } from '../api';
import { t, tx } from '../i18n';
import { icons } from '../icons';
import { useShared } from '../shared';
import { keyOf, setStage, useFocus } from '../stage';
import { Choice, Empty, Item, Items, Link, Load, Say, Spine, Status, View, accountName, clock, money, parseMoney, short, time, useAction, useArrival, useFilter, useLive, useMore, useRole, words } from '../ui';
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
    <>
      <div className="panel ledger">
        {account ? <AccountEntries key={account} id={account} name={selected ? accountName(selected.code, selected.merchant_name) : t('Account')} balance={selected?.balance_minor} /> : (
          <>
            <Say title={t('Ledger')}>{then ? t('Looking back. The accounts are shown as they stood then, not as they are today.') : accounts.data && <>{tx(due > 0 ? '{bank} baht in our bank, {due} still with the card provider.' : '{bank} baht in our bank.', { bank: <strong className="figure">{money(bank)}</strong>, due: <strong className="figure">{money(due)}</strong> })}{level && ` ${t('All of it belongs to someone.')}`}</>}</Say>
            {urgent && corrections}
            <section aria-labelledby="accounts">
              <div className="title"><h2 id="accounts">{t('Accounts')}</h2>{then && <span className="caption">{then.when}</span>}</div>
              <Load state={accounts}><Balances accounts={then?.accounts ?? accounts.data ?? []} most={then?.widest} /></Load>
            </section>
            <section aria-labelledby="journals">
              <h2 id="journals">{t('Journals')}</h2>
              <Choice label={t('Kind of journal')} value={purpose} onChange={setPurpose} options={[['', t('Everything')], ...purposes.map((p): [string, string] => [p, words(p)])]} />
              <Load state={journals}><Journals rows={journals.data ?? []} />{more(journals.data?.length, t('Open an account or a payment to see older ones.'))}</Load>
            </section>
          </>
        )}
        {(account || !urgent) && corrections}
      </div>
      <View>
        {/* An account is shown with everything that ever happened to it, so there is nothing to go back to. */}
        {!account && <Replay onStand={setThen} said={status.data && !status.error && <span className="caption">{t(failed === 0 ? '{n} checks passed at {time}' : '{failed} of {n} checks failed at {time}', { failed, n: status.data.checks.length, time: clock(status.data.checked_at) })}</span>}>
          {status.data && !status.error && <dl className="totals" title={t('Everything ever posted')}><div><dt>{t('Debits')}</dt><dd>{money(status.data.debit_minor)}</dd></div><div><dt>{t('Credits')}</dt><dd>{money(status.data.credit_minor)}</dd></div></dl>}
        </Replay>}
      </View>
    </>
  );
}

/** Every account on the side it really stands on. A merchant who owes us money moves to the left. */
function Balances({ accounts, most }: { accounts: Account[]; most?: number }) {
  // Most merchants never owe anything, and we rarely put in money of our own. An empty line for each would hide the rest.
  const seldom = (a: Account) => (a.type === 'MERCHANT_RECEIVABLE' || a.type === 'PLATFORM_FUNDS') && a.debit_minor === a.credit_minor;
  const side = (sign: 1 | -1) => accounts.filter(a => !seldom(a)).filter(a => { const n = a.debit_minor - a.credit_minor; return n === 0 ? (a.normal_side === 'D') === (sign === 1) : Math.sign(n) === sign; })
    .map(a => ({ key: a.id, amount: Math.abs(a.debit_minor - a.credit_minor), onPoint: (over: boolean) => setStage({ point: over ? keyOf(a) : '' }), label: <Link to={`/ledger/${a.id}`}>{sign === 1 && a.merchant_name ? t('Owed by {name}', { name: a.merchant_name }) : accountName(a.code, a.merchant_name)}</Link> }));
  useEffect(() => () => setStage({ point: '' }), []);
  return (
    <div className="balances">
      <div className="sides" aria-hidden="true"><span>{t('What we hold')}</span><span>{t('Whom it belongs to')}</span></div>
      <Spine left={side(1)} right={side(-1)} leftTitle={t('What we hold')} rightTitle={t('Whom it belongs to')} most={most} />
      {accounts.length === 500 && <p className="caption">{t('The first {n} accounts are shown.', { n: 500 })}</p>}
    </div>
  );
}

function AccountEntries({ id, name, balance }: { id: string; name: string; balance?: number }) {
  const [limit, more] = useMore(60);
  const state = useLive(() => get<{ account: Account; entries: Entry[] }>(`/v1/admin/ledger/accounts/${id}?limit=${limit}`), [id, limit], 3000, true);
  return (
    <section aria-labelledby="entries">
      <Link to="/ledger" className="back">{icons.back}{t('All accounts')}</Link>
      <h1 id="entries">{name}</h1>
      {balance !== undefined && <p className="headline"><span className="big">{money(balance)}<small>{t('baht')}</small></span></p>}
      <Load state={state}>
        {state.data?.entries.length === 0 ? <Empty>{t('Nothing has been posted to this account yet.')}</Empty> : (
          <Items label={t('Entries of {name}', { name })}>
            {state.data?.entries.map(e => (
              <Item key={e.id} mark={e.side === 'D' ? 'hold' : 'owe'} to={e.payment_intent_id ? `/payments/${e.payment_intent_id}` : e.settlement_batch_id ? `/settlement/${e.settlement_batch_id}` : undefined}
                name={words(e.purpose)} note={e.prepared_by ? t(e.reason ? '{time}. {who}, approved by {approver}: {reason}' : '{time}. {who}, approved by {approver}', { time: time(e.created_at), who: e.prepared_by, approver: e.approved_by ?? '', reason: e.reason ?? '' }) : time(e.created_at)}
                end={<><span className="amount">{e.side === 'D' ? t('Debit') : t('Credit')} {money(e.amount_minor)}</span><span className="caption">{t('leaves {amount}', { amount: money(e.balance_after_minor) })}</span></>} />
            ))}
          </Items>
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
      <label>{refund ? t('Taken back by the provider, in baht') : t('Arrived in the bank, in baht')}<input inputMode="decimal" required value={amount} onChange={e => setAmount(e.target.value)} /></label>
      <label className="full">{t('Reason')}<input required minLength={10} value={reason} onChange={e => setReason(e.target.value)} /></label>
      <button disabled={busy || accounts.length === 0}>{t('Propose correction')}</button>
      <button type="button" className="plain" onClick={other}>{t('Book something else')}</button>
      <div className="full caption">
        <p>{refund ? t('Look at the bank account first. This books the refund as received in full, and the difference goes to our fees.') : t('Look at the bank account first. This books the payment as received in full, and the difference goes to our fees.')}</p>
        {lines.map(l => <div key={l.account_id} className={l.side === 'D' ? 'debit' : 'credit'}>{l.side === 'D' ? t('Debit') : t('Credit')} {name(l.account_id)} {money(l.amount_minor)}</div>)}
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
  const name = (id: string) => { const a = accounts.find(x => x.id === id); return a ? accountName(a.code, a.merchant_name) : t('Unknown account'); };
  const receives = (a: Adjustment) => (JSON.parse(a.postings) as Line[]).some(p => accounts.find(x => x.id === p.account_id)?.type === 'PROVIDER_CLEARING');
  const send = async (reason: string, postings: Line[]) => {
    await post('/v1/admin/ledger/adjustments', { reason, case_id: cause?.id ?? null, postings });
    setForm({ debit: '', credit: '', amount: '', reason: '' });
    setOther(false);
    setCase('');
    await list.refresh();
    return t('Correction proposed. Someone else has to approve it.');
  };
  const submit = () => run(async () => {
    const amount = parseMoney(form.amount);
    if (!amount) throw new Error(t('Enter an amount such as 12.50.'));
    if (form.debit === form.credit) throw new Error(t('Choose two different accounts.'));
    return send(form.reason, [{ account_id: form.debit, side: 'D', amount_minor: amount }, { account_id: form.credit, side: 'C', amount_minor: amount }]);
  });
  const receivable = !!cause && cause.amount_minor !== null && !cause.received && !other;
  const pick = (field: 'debit' | 'credit', label: string) => (
    <label>{label}<select required value={form[field]} onChange={e => setForm({ ...form, [field]: e.target.value })}><option value="">{t('Choose an account')}</option>{accounts.map(a => <option key={a.id} value={a.id}>{accountName(a.code, a.merchant_name)}</option>)}</select></label>
  );
  return (
    <section aria-labelledby="corrections">
      <h2 id="corrections">{t('Corrections')}</h2>
      <p>{t('Posted journals never change. A mistake is corrected with a new journal that one person proposes and another approves.')}</p>
      {propose && cause && <p className="row"><span>{tx('For the case about {ref}: {kind}.', { ref: <strong>{short(cause.provider_ref)}</strong>, kind: words(cause.kind).toLowerCase() })}</span><button className="link" onClick={() => setCase('')}>{t('Not for a case')}</button></p>}
      {propose && receivable && <Received key={cause.id} cause={cause} accounts={accounts} busy={busy} propose={(reason, lines) => run(() => send(reason, lines))} other={() => setOther(true)} name={name} />}
      {propose && !receivable && (
        <form className="fields" onSubmit={e => { e.preventDefault(); void submit(); }}>
          {pick('debit', t('Debit'))}{pick('credit', t('Credit'))}
          <label>{t('Amount in baht')}<input inputMode="decimal" required value={form.amount} onChange={e => setForm({ ...form, amount: e.target.value })} /></label>
          <label className="full">{t('Reason')}<input required minLength={10} value={form.reason} onChange={e => setForm({ ...form, reason: e.target.value })} /></label>
          <button disabled={busy}>{t('Propose correction')}</button>
        </form>
      )}
      {note}
      {(list.data?.length ?? 0) > 0 && (
        <Items label={t('Corrections')}>
          {list.data!.map(a => (
            <Item key={a.id} mark={a.status} name={<span title={a.reason}>{a.reason}</span>} note={<>{[a.created_by, a.decided_by && t('decided by {name}', { name: a.decided_by }), time(a.created_at)].filter(Boolean).join(', ')}{a.case_id && <> <Link to={`/reconciliation?case=${a.case_id}&show=all`}>{t('Case')}</Link></>}</>} end={<Status value={a.status} />}>
              {(JSON.parse(a.postings) as Line[]).map((p, i) => <div key={i} className={p.side === 'D' ? 'debit' : 'credit'}>{p.side === 'D' ? t('Debit') : t('Credit')} {name(p.account_id)} {money(p.amount_minor)}</div>)}
              {decide && a.status === 'PROPOSED' && <>
                {receives(a) && <p className="caption">{t('Look at the bank account first. Money booked as received cannot be marked back.')}</p>}
                <div className="row actions"><button disabled={busy} onClick={() => void run(async () => { await post(`/v1/admin/ledger/adjustments/${a.id}/approve`); await list.refresh(); return t('Correction approved and posted.'); })}>{t('Approve')}</button><button className="plain" disabled={busy} onClick={() => void run(async () => { await post(`/v1/admin/ledger/adjustments/${a.id}/reject`); await list.refresh(); return t('Correction rejected.'); })}>{t('Reject')}</button></div>
              </>}
            </Item>
          ))}
        </Items>
      )}
    </section>
  );
}
