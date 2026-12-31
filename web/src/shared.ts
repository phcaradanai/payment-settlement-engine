import { createContext, useContext } from 'react';
import type { Account, Adjustment, LedgerStatus, Summary } from './api';

interface Live<T> { data?: T; error?: string; refresh: () => Promise<void> }
/** Asked for once and used by the bar, the town and the pages. Staff only: a merchant may not read any of it. */
export interface Shared { status: Omit<Live<LedgerStatus>, 'refresh'> & { refresh?: () => Promise<void> }; accounts: Live<Account[]>; summary: Live<Summary>; adjustments: Live<Adjustment[]> }
const nothing = { refresh: async () => {} };
export const SharedContext = createContext<Shared>({ status: nothing, accounts: nothing, summary: nothing, adjustments: nothing });
export const useShared = () => useContext(SharedContext);
