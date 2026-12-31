import { useState } from 'react';
import { get, post, type Batch, type BatchDetail, type BatchItem, type Merchant, type Preview } from '../api';
import { useShared } from '../shared';
import { useFocus } from '../stage';
import { Cut, Empty, Hero, Link, Load, ReasonForm, Row, Status, Steps, Table, checked, go, money, short, time, useAction, useLive, useRole, type StepState } from '../ui';

const Items = ({ rows }: { rows: BatchItem[] }) => (
  <Table label="Payments in this settlement" minor={[2, 4, 5]} head={['Order', 'Captured on', ['Amount', 'num'], ['Refunded', 'num'], ['Fee', 'num'], ['Net', 'num']]}>
    {rows.map(i => <Row key={i.intent_id} to={`/payments/${i.intent_id}`}><td><Link to={`/payments/${i.intent_id}`}>{i.reference}</Link></td><td>{time(i.captured_at)}</td><td className="num">{money(i.captured_minor)}</td><td className="num">{i.refunded_minor > 0 && money(-i.refunded_minor)}</td><td className="num">{money(-i.fee_minor)}</td><td className="num"><strong>{money(i.net_minor)}</strong></td></Row>)}
  </Table>
);

export function SettlementPage({ id }: { id?: string }) {
  const operator = useRole('operator');
  const batches = useLive(() => get<Batch[]>('/v1/admin/settlements'), [], 2000);
  const approver = useRole('approver');
  useFocus('bank');
  const owed = useShared().accounts.data?.filter(a => a.merchant_id && a.balance_minor > 0);
  const open = batches.data?.filter(b => b.status === 'OPEN') ?? [], oldest = open.at(-1);
  return (
    <>
      <Hero title="Settlement" action={!id && approver && oldest && <Link to={`/settlement/${oldest.id}`} className="button">Review {money(oldest.amount_minor)} for {oldest.merchant_name}</Link>}>
        {approver && open.length > 0 ? `${open.length === 1 ? 'One settlement waits' : `${open.length} settlements wait`} for you to approve.`
          : owed && (owed.length === 0 ? 'Nothing is owed to any merchant.' : <><strong className="figure">{money(owed.reduce((n, a) => n + a.balance_minor, 0))}</strong> baht is owed to {owed.length === 1 ? 'one merchant' : `${owed.length} merchants`}.</>)}
      </Hero>
      {id ? <Detail key={id} id={id} /> : (
        <div className="sheet">
          {operator && <Prepare onDone={batches.refresh} />}
          <section aria-labelledby="batches">
            <h2 id="batches">Batches</h2>
            <Load state={batches}>
              {batches.data?.length === 0 ? <Empty>No settlement has been prepared yet.</Empty> : (
                <Table label="Settlement batches" minor={[3, 5, 6, 7]} head={['Merchant', 'State', ['Payments', 'num'], ['Amount', 'num'], 'Prepared by', 'Approved by', 'Created', '']}>
                  {batches.data?.map(b => <Row key={b.id} to={`/settlement/${b.id}`}><td>{b.merchant_name}</td><td><Status value={b.status} label={b.status === 'OPEN' ? 'Waiting for approval' : undefined} /></td><td className="num">{b.item_count}</td><td className="num">{money(b.amount_minor)}</td><td>{b.created_by}</td><td>{b.approved_by}</td><td>{time(b.created_at)}</td><td><Link to={`/settlement/${b.id}`}>{b.status === 'OPEN' ? 'Review' : 'Open'}</Link></td></Row>)}
                </Table>
              )}
              {batches.data?.length === 200 && <p className="caption">The newest 200 are shown.</p>}
            </Load>
          </section>
        </div>
      )}
    </>
  );
}

function Prepare({ onDone }: { onDone: () => void }) {
  const merchants = useLive(() => get<Merchant[]>('/v1/admin/merchants'), [], 5000);
  const [merchant, setMerchant] = useState('');
  const [scenario, setScenario] = useState('');
  const [until, setUntil] = useState('');
  const preview = useLive(async () => (merchant ? get<Preview>(`/v1/admin/settlements/eligible?merchantId=${merchant}${until && `&cutoff=${new Date(until).toISOString()}`}`) : null), [merchant, until], 4000);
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
      <p id="until">Only payments that the provider's statement has confirmed can be paid out. Without a time, everything captured until now is included.</p>
      <form className="fields" onSubmit={e => { e.preventDefault(); void create(); }}>
        <label>Merchant<select required value={merchant} onChange={e => setMerchant(e.target.value)}><option value="">Choose a merchant</option>{merchants.data?.map(m => <option key={m.id} value={m.id}>{m.name}, owed {money(m.payable_minor)}</option>)}</select></label>
        <label>Payments captured until<input type="datetime-local" step="1" value={until} aria-describedby="until" onChange={e => setUntil(e.target.value)} /></label>
        <label>The simulated bank should<select value={scenario} onChange={e => setScenario(e.target.value)}><option value="">pay normally</option><option value="payout:timeout,payout:no_webhook">pay, but answer too late</option><option value="payout:decline">refuse the payout</option></select></label>
        <button disabled={busy || !preview.data?.item_count}>{preview.data?.item_count ? `Prepare ${money(preview.data.amount_minor)}` : 'Prepare'}</button>
      </form>
      {note}
      {merchant && preview.data && (preview.data.item_count === 0 ? <Empty>Nothing to pay out yet. {until ? 'Choose a later time, or import a provider statement in Reconciliation.' : 'Import a provider statement in Reconciliation first.'}</Empty> : <><Items rows={preview.data.items} /><Cut shown={preview.data.items.length} of={preview.data.item_count}>The settlement will contain all of them.</Cut></>)}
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
    <section aria-labelledby="batch" className="sheet batch">
      <Load state={state}>{b && (
        <>
          <div className="title"><h2 id="batch">{merchants.data?.find(m => m.id === b.merchant_id)?.name ?? 'Settlement'}</h2><Link to="/settlement">Back to all batches</Link></div>
          <p className="headline"><span className="amount">{money(b.amount_minor)}</span> baht <Status value={b.status} label={b.status === 'OPEN' ? 'Waiting for approval' : undefined} /></p>
          <Steps label="How far this settlement has come" steps={['Prepared', 'Approved', 'Sent to the bank', 'Paid'].map((name, i) => [name, marks[b.status]?.[i] ?? 'ahead'])}>{steps[b.status]}{b.failure_reason && ` Reason: ${b.failure_reason}`}</Steps>
          {b.status === 'OPEN' && (
            <div className="row actions">
              {approver && <button disabled={busy} onClick={() => void run(async () => { await post(`/v1/admin/settlements/${id}/approve`, { expected_amount_minor: b.amount_minor }); await state.refresh(); return 'Approved.'; })}>Approve {money(b.amount_minor)}</button>}
              {canCancel && <ReasonForm label="Cancel settlement" danger onDone={state.refresh} action={async reason => { await post(`/v1/admin/settlements/${id}/cancel`, { reason }); }} />}
            </div>
          )}
          {note}
          <dl className="facts">
            <div><dt>Prepared by</dt><dd>{b.created_by}, {time(b.created_at)}</dd></div>
            {b.approved_by && <div><dt>Approved by</dt><dd>{b.approved_by}, {time(b.approved_at)}</dd></div>}
            <div><dt>Payments captured until</dt><dd>{time(b.cutoff)}</dd></div>
            <div><dt>Payout reference</dt><dd>{b.payout_ref}</dd></div>
            {state.data!.attempts.map(a => <div key={a.id}><dt>Bank's answer</dt><dd><Status value={a.status} /> {checked(a.checks)} {a.provider_ref && `reference ${short(a.provider_ref)}`}</dd></div>)}
          </dl>
          <Items rows={state.data!.items} /><Cut shown={state.data!.items.length} of={b.item_count} />
        </>
      )}</Load>
    </section>
  );
}
