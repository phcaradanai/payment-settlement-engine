import type { ReactNode } from 'react';

const Icon = ({ children }: { children: ReactNode }) => <svg viewBox="0 0 24 24" width="22" height="22" fill="none" stroke="currentColor" strokeWidth="1.9" strokeLinecap="round" strokeLinejoin="round" aria-hidden="true">{children}</svg>;

export const icons: Record<string, ReactNode> = {
  ledger: <Icon><path d="M3.5 6h17M12 6v14M6 10.5h3M6 14.5h3M15 10.5h3M15 14.5h3" /></Icon>,
  payments: <Icon><rect x="3" y="5.5" width="18" height="13" rx="2.5" /><path d="M3 10h18M7 14.5h3" /></Icon>,
  settlement: <Icon><path d="M4 9.5 12 5l8 4.5M5.5 19h13M7 12.5V16M12 12.5V16M17 12.5V16" /></Icon>,
  reconciliation: <Icon><circle cx="9" cy="12" r="5.5" /><circle cx="15" cy="12" r="5.5" /></Icon>,
  notifications: <Icon><path d="M6 16.5V11a6 6 0 0 1 12 0v5.5l1.5 1.5h-15ZM10 20.5h4" /></Icon>,
  operations: <Icon><path d="M3 12.5h4l2.5-6 4.5 11 2.5-5H21" /></Icon>,
  night: <Icon><path d="M19.5 14.2A8 8 0 1 1 9.8 4.5a6.4 6.4 0 0 0 9.7 9.7Z" /></Icon>,
  day: <Icon><circle cx="12" cy="12" r="4" /><path d="M12 3v2M12 19v2M3 12h2M19 12h2M5.6 5.6 7 7M17 17l1.4 1.4M18.4 5.6 17 7M7 17l-1.4 1.4" /></Icon>,
  done: <Icon><path d="m5.5 12.5 4.3 4.3 8.7-9.3" strokeWidth="2.4" /></Icon>,
  wait: <Icon><path d="M12 4a8 8 0 1 0 8 8" strokeWidth="2.4" /></Icon>,
  bad: <Icon><path d="M12 6v7.5M12 17.6v.1" strokeWidth="2.6" /></Icon>,
  idle: <Icon><path d="M7 12h10" strokeWidth="2.4" /></Icon>,
  hold: <Icon><path d="M12 5v13M6.5 12.5 12 18l5.5-5.5" strokeWidth="2.2" /></Icon>,
  owe: <Icon><path d="M12 19V6M6.5 11.5 12 6l5.5 5.5" strokeWidth="2.2" /></Icon>,
  play: <Icon><path d="M8 5.5v13l10.5-6.5Z" fill="currentColor" /></Icon>,
  pause: <Icon><path d="M8.5 6v12M15.5 6v12" strokeWidth="3.6" /></Icon>,
  close: <Icon><path d="m6.5 6.5 11 11M17.5 6.5l-11 11" /></Icon>,
  back: <Icon><path d="M14.5 6 8.5 12l6 6" /></Icon>,
  on: <Icon><path d="m9.5 6 6 6-6 6" /></Icon>,
  search: <Icon><circle cx="10.8" cy="10.8" r="6.3" /><path d="m15.6 15.6 4.4 4.4" /></Icon>,
  shop: <Icon><path d="M4.5 10 6 5h12l1.5 5M5.5 12.5V19h13v-6.5M4.5 10a2.5 2.5 0 0 0 5 0 2.5 2.5 0 0 0 5 0 2.5 2.5 0 0 0 5 0" /></Icon>,
  operator: <Icon><rect x="5" y="4.5" width="14" height="15" rx="2.5" /><path d="M8.5 9h7M8.5 12.5h7M8.5 16h4" /></Icon>,
  approver: <Icon><path d="M12 3.8 18.8 6v5.6c0 4-2.8 7-6.8 8.6-4-1.6-6.8-4.6-6.8-8.6V6Z" /><path d="m9 11.8 2.2 2.2 4-4.2" /></Icon>,
  auditor: <Icon><path d="M3 12s3.2-6 9-6 9 6 9 6-3.2 6-9 6-9-6-9-6Z" /><circle cx="12" cy="12" r="2.6" /></Icon>,
  leave: <Icon><path d="M14 4.5H6.5A1.5 1.5 0 0 0 5 6v12a1.5 1.5 0 0 0 1.5 1.5H14M10.5 12H20M16.5 8.5 20 12l-3.5 3.5" /></Icon>,
};
