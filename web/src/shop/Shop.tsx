import { useEffect, type ReactNode } from 'react';
import { get, type ShopProfile } from '../api';
import { Load, View, useLive } from '../ui';
import { NotificationsPage } from '../pages/Notifications';
import { PaymentsPage } from '../pages/Payments';
import { DrawerPage } from './Drawer';
import { MoneyPage } from './Money';
import { ProductsPage } from './Products';
import { SalesPage } from './Sales';
import { SellPage } from './Sell';
import { SettingsPage } from './Settings';
import { ShopContext, openTill } from './till';

/** Everything the people of one shop see. `frame` is the rail around it, which wants to know the name of the shop. */
export function Shop({ page, path, onName, frame }: { page: string; path: string[]; onName: (name: string) => void; frame: (shop: ShopProfile | undefined) => ReactNode }) {
  const state = useLive(() => get<ShopProfile>('/v1/shop'), [], 60_000);
  const shop = state.data;
  if (shop) openTill(shop.id);
  useEffect(() => { onName(shop?.name ?? ''); }, [shop?.name]); // eslint-disable-line
  return (
    <>
      {frame(shop)}
      {!shop ? <main data-page={page}><div className="panel"><Load state={state}>{null}</Load></div></main> : (
        <ShopContext.Provider value={{ shop, refresh: state.refresh }}>
          <main key={page} data-page={page}>
            {page === 'sell' && <SellPage id={path[1]} />}
            {page === 'sales' && <SalesPage id={path[1]} />}
            {page === 'products' && <ProductsPage id={path[1]} />}
            {page === 'money' && <><MoneyPage /><View /></>}
            {page === 'drawer' && <DrawerPage />}
            {page === 'settings' && <SettingsPage part={path[1]} />}
            {page === 'payments' && <PaymentsPage id={path[1]} />}
            {page === 'notifications' && <NotificationsPage />}
          </main>
        </ShopContext.Provider>
      )}
    </>
  );
}
