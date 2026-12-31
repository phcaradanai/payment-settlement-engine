import { useState } from 'react';
import { get, post, type Batch, type BatchDetail, type BatchItem, type Merchant, type Preview } from '../api';
import { useShared } from '../shared';
import { useFocus } from '../stage';
import { Cut, Empty, Item, Items, Link, Load, ReasonForm, Say, Status, Steps, Top, View, checked, go, money, short, time, useAction, useLive, useRole, useSite, type StepState, when } from '../ui';

const Paid = ({ rows }: { rows: BatchItem[] }) => (
  <Items label="Payments in this settlement">
    {rows.map(i => <Item key={i.intent_id} mark="done" to={`/payments/${i.intent_id}`} name={i.reference} note={`${money(i.captured_minor)}${i.refunded_minor > 0 ? `, refunded ${money(i.refunded_minor)}` : ''}, fee ${money(i.fee_minor)}, captured ${when(i.captured_at)}`} end={<span className="amount">{money(i.net_minor)}</span>} />)}
  </Items>
);

export function SettlementPage({ id }: { id?: string }) {
  const operator = useRole('operator');
  const batches = useLive(() => get<Batch[]>('/v1/admin/settlements'), [], 2000);
  const approver = useRole('approver');
  useFocus('bank');
  const accounts = useShared().accounts.data;
  // What a merchant owes us is kept back from their payout, so it is not owed to them.
  const owed = accounts?.filter(a => a.type === 'MERCHANT_PAYABLE').map(a => a.balance_minor - (accounts.find(d => d.type === 'MERCHANT_RECEIVABLE' && d.merchant_id === a.merchant_id)?.balance_minor ?? 0)).filter(n => n > 0);
  const open = batches.data?.filter(b => b.status === 'OPEN') ?? [], oldest = open.at(-1);
  return (
    <>
      <div className="panel">
        <Say title="Settlement" action={!id && approver && oldest && <Link to={`/settlement/${oldest.id}`} className="button">Review {money(oldest.amount_minor)} for {oldest.merchant_name}</Link>}>
          {approver && open.length > 0 ? `${open.length === 1 ? 'One settlement waits' : `${open.length} settlements wait`} for you to approve.`
            : owed && (owed.length === 0 ? 'Nothing is owed to any merchant.' : <><strong className="figure">{money(owed.reduce((n, minor) => n + minor, 0))}</strong> baht is owed to {owed.length === 1 ? 'one merchant' : `${owed.length} merchants`}.</>)}
        </Say>
        {operator && <Prepare onDone={batches.refresh} />}
        <section aria-labelledby="batches">
          <h2 id="batches">Batches</h2>
          <Load state={batches}>
            {batches.data?.length === 0 ? <Empty>No settlement has been prepared yet.</Empty> : (
              <Items label="Settlement batches">
                {batches.data?.map(b => <Item key={b.id} to={`/settlement/${b.id}`} current={b.id === id} mark={b.status} place={`m-${b.merchant_id}`} name={b.merchant_name} note={`${b.item_count === 1 ? 'One payment' : `${b.item_count} payments`}, ${when(b.created_at)}`}
                  end={<><span className="amount">{money(b.amount_minor)}</span><Status value={b.status} label={b.status === 'OPEN' ? 'Waiting for approval' : undefined} /></>} />)}
              </Items>
            )}
            {batches.data?.length === 200 && <p className="caption">The newest 200 are shown.</p>}
          </Load>
        </section>
      </div>
      {id && <Detail key={id} id={id} />}
      <View />
    </>
  );
}

/** Up to this many shops are shown side by side. More of them go into a list to choose from. */
const FEW = 5;

const net = (m: Merchant) => m.payable_minor - m.receivable_minor;

function Prepare({ onDone }: { onDone: () => void }) {
  const merchants = useLive(() => get<Merchant[]>('/v1/admin/merchants'), [], 5000);
  const [merchant, setMerchant] = useState('');
  const [scenario, setScenario] = useState('');
  const [until, setUntil] = useState('');
  const { sandbox } = useSite();
  const preview = useLive(async () => (merchant ? get<Preview>(`/v1/admin/settlements/eligible?merchantId=${merchant}${until && `&cutoff=${new Date(until).toISOString()}`}`) : null), [merchant, until], 4000);
  useFocus(merchant && `m-${merchant}`);
  const { busy, run, note } = useAction();
  const create = () => run(async () => {
    // The cutoff is the one on screen, so payments captured since then are not slipped in.
    const b = await post<Batch>('/v1/admin/settlements', { merchant_id: merchant, cutoff: preview.data!.cutoff, sandbox_scenario: scenario || null });
    onDone();
    go(`/settlement/${b.id}`);
  });
  return (
    <section aria-labelledby="prepare">
      <h2 id="prepare">Prepare a settlement</h2>
      <p id="until" className="caption">Only payments that the provider's statement has confirmed can be paid out. Without a time, everything captured until now is included.</p>
      <form className="fields uneven" onSubmit={e => { e.preventDefault(); void create(); }}>
        {(merchants.data?.length ?? 0) <= FEW
          ? <fieldset><legend>Merchant</legend><div className="shops">{merchants.data?.map(m => <label key={m.id}><input type="radio" name="merchant" required checked={merchant === m.id} onChange={() => setMerchant(m.id)} />{m.name}<span className="owed"><span className="amount">{money(Math.abs(net(m)))}</span><small>{net(m) < 0 ? 'owes us' : 'owed'}</small></span></label>)}</div></fieldset>
          : <label className="full">Merchant<select required value={merchant} onChange={e => setMerchant(e.target.value)}><option value="">Choose a merchant</option>{merchants.data?.map(m => <option key={m.id} value={m.id}>{m.name}, {net(m) < 0 ? 'owes us' : 'owed'} {money(Math.abs(net(m)))}</option>)}</select></label>}
        <label className={sandbox ? undefined : 'full'}>Payments captured until<input type="datetime-local" step="1" value={until} aria-describedby="until" onChange={e => setUntil(e.target.value)} /></label>
        {sandbox && <label>The simulated bank should<select value={scenario} onChange={e => setScenario(e.target.value)}><option value="">pay normally</option><option value="payout:timeout,payout:no_webhook">pay, but answer too late</option><option value="payout:decline">refuse the payout</option></select></label>}
        <button className="large" disabled={busy || !preview.data?.amount_minor}>{preview.data?.amount_minor ? `Prepare ${money(preview.data.amount_minor)}` : 'Prepare'}</button>
      </form>
      {note}
      {merchant && !!preview.data?.recovered_minor && <p className="note">{preview.data.amount_minor > 0 ? `The payments are worth ${money(preview.data.gross_minor)}. ${money(preview.data.recovered_minor)} is kept back, because the merchant refunded that much after it had been paid out.` : preview.data.item_count > 0 ? `The payments are worth ${money(preview.data.gross_minor)}, but the merchant still owes us ${money(preview.data.recovered_minor)}. There is nothing to pay out until more has come in.` : `The merchant still owes us ${money(preview.data.recovered_minor)} for refunds of money that had been paid out.`}</p>}
      {merchant && preview.data && (preview.data.item_count === 0 ? <Empty>Nothing to pay out yet. {until ? 'Choose a later time, or import a provider statement in Reconciliation.' : 'Import a provider statement in Reconciliation first.'}</Empty> : <><Paid rows={preview.data.items} /><Cut shown={preview.data.items.length} of={preview.data.item_count}>The settlement will contain all of them.</Cut></>)}
      {preview.error && <p className="note bad" role="alert">{preview.error}</p>}
    </section>
  );
}

function Detail({ id }: { id: string }) {
  const state = useLive(() => get<BatchDetail>(`/v1/admin/settlements/${id}`), [id], 1000);
  const merchants = useLive(() => get<Merchant[]>('/v1/admin/merchants'), [], 60_000);
  const approver = useRole('approver');
  const canCancel = useRole('operator', 'approver');
  const { busy, run, note } = useAction();
  const b = state.data?.batch;
  useFocus(b && `m-${b.merchant_id}`);
  const marks: Record<string, StepState[]> = { OPEN: ['done', 'busy'], LOCKED: ['done', 'now'], PROCESSING: ['done', 'done', 'busy'], UNKNOWN: ['done', 'done', 'busy'], PAID: ['done', 'done', 'done', 'now'], FAILED: ['done', 'done', 'done', 'stopped'], CANCELLED: ['done', 'stopped'] };
  const steps: Record<string, string> = {
    OPEN: 'The payments and the amount are frozen. Someone other than the person who prepared it has to approve.', LOCKED: 'Approved. The payout is about to be sent.',
    PROCESSING: 'The payout was sent and is not confirmed yet. Nothing is booked.', UNKNOWN: 'The payout was sent but the answer never came. It is being looked up. Nothing is booked and nothing is sent twice.',
    PAID: 'The payout is confirmed and booked.', FAILED: 'The payout was refused. Nothing was booked, and the payments can go into a new settlement.', CANCELLED: 'Cancelled before approval. The payments are free again.',
  };
  return (
    <section aria-labelledby="batch" className="panel detail">
      <Load state={state}>{b && (
        <>
          <Top id="batch" name={merchants.data?.find(m => m.id === b.merchant_id)?.name ?? 'Settlement'} to="/settlement" back="Close" />
          <div className="headline"><span className="big">{money(b.amount_minor)}<small>baht</small></span><span className="pill"><Status value={b.status} label={b.status === 'OPEN' ? 'Waiting for approval' : undefined} /></span></div>
          <Steps label="How far this settlement has come" steps={['Prepared', 'Approved', 'Sent to the bank', 'Paid'].map((name, i) => [name, marks[b.status]?.[i] ?? 'ahead'])}>{steps[b.status]}{b.failure_reason && ` Reason: ${b.failure_reason}`}</Steps>
          {b.status === 'OPEN' && (
            <div className="row actions">
              {approver && <button className="large" disabled={busy} onClick={() => void run(async () => { await post(`/v1/admin/settlements/${id}/approve`, { expected_amount_minor: b.amount_minor }); await state.refresh(); return 'Approved.'; })}>Approve {money(b.amount_minor)}</button>}
              {canCancel && <ReasonForm label="Cancel settlement" danger onDone={state.refresh} action={async reason => { await post(`/v1/admin/settlements/${id}/cancel`, { reason }); }} />}
            </div>
          )}
          {note}
          <dl className="facts">
            <div><dt>Prepared by</dt><dd>{b.created_by}, {time(b.created_at)}</dd></div>
            {b.approved_by && <div><dt>Approved by</dt><dd>{b.approved_by}, {time(b.approved_at)}</dd></div>}
            {b.recovered_minor > 0 && <div><dt>Worth of the payments</dt><dd>{money(b.gross_minor)}</dd></div>}
            {b.recovered_minor > 0 && <div><dt>Kept back</dt><dd>{money(b.recovered_minor)}, refunded after it had been paid out</dd></div>}
            <div><dt>Payments captured until</dt><dd>{time(b.cutoff)}</dd></div>
            <div><dt>Payout reference</dt><dd>{b.payout_ref}</dd></div>
            {state.data!.attempts.map(a => <div key={a.id}><dt>Bank's answer</dt><dd><Status value={a.status} /> {checked(a.checks)} {a.provider_ref && `reference ${short(a.provider_ref)}`}</dd></div>)}
          </dl>
          <section><h3>Payments</h3><Paid rows={state.data!.items} /><Cut shown={state.data!.items.length} of={b.item_count} /></section>
        </>
      )}</Load>
    </section>
  );
}
