export type Role = 'merchant' | 'operator' | 'approver' | 'auditor';
/** Without a token it is a session of the company's sign-in: the browser holds it in a cookie that this code cannot read. */
export interface Session { name: string; role: Role; token: string | null }
/** What this installation offers. */
export interface Site { single_sign_on: string | null; staff_keys: boolean; sandbox: boolean }
export interface Caller { name: string; role: Role; merchant_id: string | null }

const KEY = 'pse-session';
export const loadSession = (): Session | null => JSON.parse(sessionStorage.getItem(KEY) ?? 'null');
export const saveSession = (s: Session | null) => (s ? sessionStorage.setItem(KEY, JSON.stringify(s)) : sessionStorage.removeItem(KEY));

// Pages ask for news by themselves, all day. The API has to know when a person did something, or an abandoned screen would never lock.
let touched = 1, told = 0;
for (const kind of ['pointerdown', 'pointermove', 'keydown', 'wheel']) addEventListener(kind, () => { touched = Date.now(); }, { passive: true, capture: true });

export class ApiError extends Error {
  constructor(readonly status: number, readonly code: string, message: string, readonly requestId?: string) { super(message); }
}

export async function call<T>(method: 'GET' | 'POST' | 'PUT', path: string, body?: unknown, key?: string): Promise<T> {
  const session = loadSession();
  const byPerson = touched > told;
  if (byPerson) told = Date.now();
  let response: Response;
  try {
    response = await fetch(path, {
      method,
      headers: {
        ...(session?.token && { Authorization: `Bearer ${session.token}` }),
        ...(byPerson && { 'Pse-Person': '1' }),
        ...(body !== undefined && { 'Content-Type': 'application/json' }),
        ...(key && { 'Idempotency-Key': key }),
      },
      body: body === undefined ? undefined : JSON.stringify(body),
      // A read that hangs must become a visible error, or old numbers would stay on screen as if they were current.
      signal: method === 'GET' ? AbortSignal.timeout(30_000) : undefined,
    });
  } catch {
    throw new ApiError(0, 'unreachable', 'The API cannot be reached. Check that it is running, then try again.');
  }
  const text = await response.text();
  if (!response.ok) {
    if (response.status === 401 && session) { saveSession(null); window.dispatchEvent(new CustomEvent('pse-signed-out', { detail: session.token === null })); }
    let problem: { code?: string; detail?: string; request_id?: string } = {};
    try { problem = JSON.parse(text); } catch { /* not a problem document */ }
    throw new ApiError(response.status, problem.code ?? 'error', problem.detail ?? `The API answered ${response.status}.`, problem.request_id);
  }
  return (text ? JSON.parse(text) : undefined) as T;
}
export const get = <T,>(path: string) => call<T>('GET', path);
export const post = <T,>(path: string, body: unknown = {}, key?: string) => call<T>('POST', path, body, key);

export interface Payment {
  id: string; merchant_id: string; reference: string; amount_minor: number; currency: string; status: string; refund_status: string; authorized_minor: number; captured_minor: number;
  fee_minor: number; refunded_minor: number; refund_pending_minor: number; fee_reversed_minor: number; merchant_net_minor: number; sandbox_scenario: string | null; last_error: string | null;
  version: number; created_at: string; captured_at: string | null; provider_settled_at: string | null;
}
export interface Refund { id: string; amount_minor: number; fee_reversal_minor: number; status: string; after_payout: boolean; reason: string | null; created_at: string; provider_settled_at: string | null }
export interface Attempt { id: string; operation: string; external_id: string; intent_id: string | null; batch_id: string | null; amount_minor: number; status: string; provider_ref: string | null; decline_reason: string | null; checks: number; next_check_at: string; created_at: string; completed_at: string | null }
export interface Payout { batch_id: string; status: string; net_minor: number; completed_at: string | null }
export interface PaymentDetail { payment: Payment; refunds: Refund[]; attempts: Attempt[]; payout: Payout | null }
export interface Page<T> { items: T[]; next_before: string | null }
export interface Account { id: string; code: string; type: string; normal_side: 'D' | 'C'; merchant_id: string | null; merchant_name: string | null; debit_minor: number; credit_minor: number; balance_minor: number }
export interface Entry { id: number; journal_id: string; business_event_id: string; purpose: string; side: 'D' | 'C'; amount_minor: number; balance_after_minor: number; payment_intent_id: string | null; settlement_batch_id: string | null; created_at: string; prepared_by: string | null; approved_by: string | null; reason: string | null }
export interface Posting { line_no: number; account_id: string; code: string; merchant_name: string | null; side: 'D' | 'C'; amount_minor: number }
export interface Journal { id: string; seq: number; business_event_id: string; purpose: string; total_minor: number; payment_intent_id: string | null; settlement_batch_id: string | null; created_at: string; postings: Posting[] }
export interface Adjustment { id: string; postings: string; reason: string; case_id: string | null; status: string; created_by: string; decided_by: string | null; created_at: string }
export interface Merchant { id: string; name: string; fee_bps: number; webhook_url: string | null; payable_minor: number; payable_account_id: string; receivable_minor: number; receivable_limit_minor: number }
export interface BatchItem { intent_id: string; reference: string; captured_at: string; captured_minor: number; refunded_minor: number; fee_minor: number; net_minor: number; released_at: string | null }
export interface Batch { id: string; merchant_id: string; merchant_name?: string; status: string; cutoff: string; item_count: number; amount_minor: number; gross_minor: number; recovered_minor: number; payout_ref: string; provider_ref: string | null; created_by: string; approved_by: string | null; failure_reason: string | null; created_at: string; approved_at: string | null; completed_at: string | null }
export interface BatchDetail { batch: Batch; items: BatchItem[]; attempts: Attempt[]; journal_id: string | null }
export interface Preview { cutoff: string; item_count: number; amount_minor: number; gross_minor: number; recovered_minor: number; items: BatchItem[] }
export interface Case { id: string; source: string; kind: string; status: string; line_status: string | null; correction_status: string | null; intent_id: string | null; operation: string | null; amount_minor: number | null; received: boolean; provider_ref: string; expected: string | null; actual: string | null; created_at: string; resolved_by: string | null; resolution: string | null }
export interface StatementImport { id: string; source: string; checksum: string; line_count: number; matched_count: number; exception_count: number; imported_by: string; received_at: string }
export interface ImportResult { import_id: string; lines: number; matched: number; cases_opened: number; duplicate: boolean }
export interface Statement { batch_ref: string; coverage_through: string; lines: number; csv: string; sha256: string }
export interface Invariant { check: string; violations: number; sample: string | null }
export interface LedgerStatus { checked_at: string; debit_minor: number; credit_minor: number; checks: Invariant[] }
export interface Summary { unresolved_attempts: number; stuck_attempts: number; oldest_unresolved_seconds: number; outbox_backlog: number; outbox_oldest_seconds: number; webhooks_waiting: number; webhooks_rejected: number; deliveries_pending: number; deliveries_dead: number; open_cases: number; settlements_awaiting_approval: number; settlements_unresolved: number; settlements_unfunded: number; backup_receiving: boolean | null }
export interface Delivery { id: string; merchant_name: string; event_type: string; status: string; tries: number; last_status: number | null; last_error: string | null; created_at: string }
export interface WebhookEvent { event_id: string; status: string; deliveries: number; note: string | null; kind: string | null; external_id: string | null; received_at: string }
export interface AuditEntry { id: number; at: string; actor: string; role: string; action: string; resource: string; outcome: string; reason: string | null }
export interface StaffMember { id: string; name: string; created_at: string; last_sign_in_at: string; disabled_at: string | null; open_sessions: number }
export interface WebhookSettings { url: string | null; secret: string; secret_version: number; previous_secret: string | null; previous_until: string | null }
export interface MerchantDelivery { event_id: string; event_type: string; status: string; tries: number; last_status: number | null; last_error: string | null; created_at: string; delivered_at: string | null }
export interface ApiKey { id: string; prefix: string; created_at: string; expires_at: string | null; revoked_at: string | null }
