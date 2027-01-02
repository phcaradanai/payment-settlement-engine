import type { Journal } from '../api';
import { t } from '../i18n';
import { Empty, Link, Spine, accountName, time, words, type Slice } from '../ui';

const slices = (j: Journal, side: 'D' | 'C'): Slice[] => j.postings.filter(p => p.side === side).map(p => ({ key: String(p.line_no), amount: p.amount_minor, label: <Link to={`/ledger/${p.account_id}`}>{accountName(p.code, p.merchant_name)}</Link> }));

export function Journals({ rows, linked = true }: { rows: Journal[]; linked?: boolean }) {
  if (rows.length === 0) return <Empty>{t('No journals yet. A journal is posted when a payment is captured.')}</Empty>;
  const most = Math.max(...rows.map(j => j.total_minor));
  return (
    <div className="journals">
      <div className="sides" aria-hidden="true"><span>{t('Debit')}</span><span>{t('Credit')}</span></div>
      <ol>
        {rows.map(j => (
          <li key={j.id}>
            <div className="head">
              <strong>{words(j.purpose)}</strong>
              <time dateTime={j.created_at}>{time(j.created_at)}</time>
              {linked && j.payment_intent_id && <Link to={`/payments/${j.payment_intent_id}`}>{t('Open payment')}</Link>}
              {linked && j.settlement_batch_id && <Link to={`/settlement/${j.settlement_batch_id}`}>{t('Open settlement')}</Link>}
              <span className="ref" title={j.business_event_id}>{t('No. {number}', { number: j.seq })}</span>
            </div>
            <Spine left={slices(j, 'D')} right={slices(j, 'C')} leftTitle={t('Debit')} rightTitle={t('Credit')} most={most} />
          </li>
        ))}
      </ol>
    </div>
  );
}
