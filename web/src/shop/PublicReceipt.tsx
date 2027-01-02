import { useState } from 'react';
import { ApiError, get, post, type Receipt } from '../api';
import { t } from '../i18n';
import { money, useAction, useLive } from '../ui';
import { PaperWithTools } from './Paper';

/** What a customer sees after scanning the code of a bill or of a receipt. Nobody signs in here. */
export function PublicReceipt({ token }: { token: string }) {
  const [missing, setMissing] = useState(false);
  const state = useLive(async () => { try { return await get<Receipt>(`/v1/receipts/${encodeURIComponent(token)}`); } catch (e) { if (e instanceof ApiError && e.status === 404) setMissing(true); throw e; } }, [token], 3000);
  const { busy, run, note } = useAction();
  const r = state.data;
  return (
    <main className="customer">
      {missing ? <div className="panel"><h1>{t('There is no receipt here')}</h1><p>{t('The address may be incomplete. Ask the shop to send it again.')}</p></div> : r && <>
        {r.state === 'CHECKING' && <p className="note" role="status">{t('Your bank has not answered yet. Do not pay again: this page changes by itself.')}</p>}
        {r.state === 'HELD' && <p className="note" role="status">{t('Your card was accepted. The shop has not taken the money yet. Do not pay again.')}</p>}
        {r.state === 'FAILED' && <p className="note bad" role="alert">{t('The card was refused. No money was taken. Ask the shop for another way to pay.')}</p>}
        <PaperWithTools of={r} />
        {r.can_pay && <div className="panel pay"><button className="large" disabled={busy} onClick={() => void run(async () => { await post(`/v1/receipts/${encodeURIComponent(token)}/pay`); await state.refresh(); })}>{t('Pay {amount} baht with a simulated card', { amount: money(r.amount_minor) })}</button>{note}</div>}
      </>}
      {!r && !missing && state.error && <p className="note bad" role="alert">{state.error}</p>}
    </main>
  );
}
