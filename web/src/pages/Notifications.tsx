import { useEffect, useState } from 'react';
import { call, get, post, type MerchantDelivery, type WebhookSettings } from '../api';
import { t } from '../i18n';
import { Empty, Item, Items, Load, Say, Status, View, time, useAction, useLive, when, words } from '../ui';

/** What a merchant's own programmer needs: where we send, how to check that it was us, and what their server answered. */
export function NotificationsPage() {
  const settings = useLive(() => get<WebhookSettings>('/v1/merchant/webhook'), [], 15_000);
  const sent = useLive(() => get<MerchantDelivery[]>('/v1/merchant/webhook/deliveries?limit=30'), [], 2000);
  const [url, setUrl] = useState<string>();
  const [shown, setShown] = useState(false);
  const [overlap, setOverlap] = useState('1440');
  const address = useAction(), secret = useAction();
  const s = settings.data;
  useEffect(() => { if (s && url === undefined) setUrl(s.url ?? ''); }, [s, url]);
  const save = () => address.run(async () => { await call('PUT', '/v1/merchant/webhook', { url: url || null }); await settings.refresh(); return url ? t('Saved. Send a test to see whether it arrives.') : t('Saved. Nothing will be sent.'); });
  const test = () => address.run(async () => { await post('/v1/merchant/webhook/test'); await sent.refresh(); return t('A test is on its way. The answer appears in the list below.'); });
  const replace = () => secret.run(async () => { await post('/v1/merchant/webhook/secret/rotate', { overlap_minutes: Number(overlap) }); await settings.refresh(); setShown(true); return t('This is the new secret.'); });
  return (
    <>
      <div className="panel">
        <Say title={t('Notifications')}>{t('When a payment, a refund or a payout changes, we tell your server.')}</Say>
        <Load state={settings}>{s && <>
          <section aria-labelledby="address">
            <h2 id="address">{t('Your server')}</h2>
            <form className="fields" onSubmit={e => { e.preventDefault(); void save(); }}>
              <label className="full">{t('Address')}<input type="url" placeholder="https://shop.example/payments" maxLength={500} value={url ?? ''} onChange={e => setUrl(e.target.value.trim())} /></label>
              <button className="half" disabled={address.busy || url === (s.url ?? '')}>{t('Save')}</button>
              <button type="button" className="plain half" disabled={address.busy || !s.url} onClick={() => void test()}>{t('Send a test')}</button>
            </form>
            {address.note}
          </section>
          <section aria-labelledby="secret">
            <h2 id="secret">{t('Signing secret')}</h2>
            <p>{t('Every notification is signed with it, the way the Standard Webhooks libraries expect. Check the signature before you believe what a notification says.')}</p>
            {shown ? <p className="issued"><code>{s.secret}</code></p> : <p className="row"><button className="plain" onClick={() => setShown(true)}>{t('Show the secret')}</button></p>}
            {s.previous_until && <p className="caption">{t('Until {time} everything is signed with the old secret as well.', { time: time(s.previous_until) })}</p>}
            <form className="fields uneven" onSubmit={e => { e.preventDefault(); void replace(); }}>
              <label>{t('Sign with the old one as well')}<select value={overlap} onChange={e => setOverlap(e.target.value)}><option value="1440">{t('for a day')}</option><option value="60">{t('for an hour')}</option><option value="0">{t('not at all, it leaked')}</option></select></label>
              <button className="plain half" disabled={secret.busy}>{t('Replace the secret')}</button>
            </form>
            {secret.note}
          </section>
        </>}</Load>
        <section aria-labelledby="sent">
          <h2 id="sent">{t('Sent to you')}</h2>
          <Load state={sent}>{sent.data?.length === 0 ? <Empty>{t('No notification has been sent yet.')}</Empty> : (
            <Items label={t('Notifications')}>
              {sent.data?.map(d => <Item key={d.event_id} mark={d.status} name={words(d.event_type.replace('.', ' '))} note={`${when(d.created_at)}${d.tries > 1 ? `, ${t('tried {n} times', { n: d.tries })}` : ''}`}
                end={<><Status value={d.status} />{(d.last_status || d.last_error) && <span className="caption">{d.last_status ? t('you answered {status}', { status: d.last_status }) : words(d.last_error!)}</span>}</>} />)}
            </Items>)}
          </Load>
        </section>
      </div>
      <View />
    </>
  );
}
