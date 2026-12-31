import type { ReactNode } from 'react';

const Icon = ({ children }: { children: ReactNode }) => <svg viewBox="0 0 24 24" width="22" height="22" fill="none" stroke="currentColor" strokeWidth="1.9" strokeLinecap="round" strokeLinejoin="round" aria-hidden="true">{children}</svg>;

export const icons: Record<string, ReactNode> = {
  ledger: <Icon><path d="M3.5 6h17M12 6v14M6 10.5h3M6 14.5h3M15 10.5h3M15 14.5h3" /></Icon>,
  payments: <Icon><rect x="3" y="5.5" width="18" height="13" rx="2.5" /><path d="M3 10h18M7 14.5h3" /></Icon>,
  settlement: <Icon><path d="M4 9.5 12 5l8 4.5M5.5 19h13M7 12.5V16M12 12.5V16M17 12.5V16" /></Icon>,
  reconciliation: <Icon><circle cx="9" cy="12" r="5.5" /><circle cx="15" cy="12" r="5.5" /></Icon>,
  operations: <Icon><path d="M3 12.5h4l2.5-6 4.5 11 2.5-5H21" /></Icon>,
  night: <Icon><path d="M19.5 14.2A8 8 0 1 1 9.8 4.5a6.4 6.4 0 0 0 9.7 9.7Z" /></Icon>,
  day: <Icon><circle cx="12" cy="12" r="4" /><path d="M12 3v2M12 19v2M3 12h2M19 12h2M5.6 5.6 7 7M17 17l1.4 1.4M18.4 5.6 17 7M7 17l-1.4 1.4" /></Icon>,
  leave: <Icon><path d="M14 4.5H6.5A1.5 1.5 0 0 0 5 6v12a1.5 1.5 0 0 0 1.5 1.5H14M10.5 12H20M16.5 8.5 20 12l-3.5 3.5" /></Icon>,
};
