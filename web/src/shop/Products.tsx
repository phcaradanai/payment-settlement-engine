import { useRef, useState, type FormEvent } from 'react';
import { call, get, post, type Product } from '../api';
import { art } from '../art';
import { many, t } from '../i18n';
import { icons } from '../icons';
import { Load, Say, Top, go, money, parseMoney, useAction, useFilter, useLive } from '../ui';
import { nameOfArt, Picture } from './Picture';
import { smaller } from './photo';
import { addSamples } from './Start';
import { useShop } from './till';

export function ProductsPage({ id }: { id?: string }) {
  const { shop } = useShop();
  const list = useLive(() => get<Product[]>('/v1/shop/products'), [], 15_000);
  const [adding] = useFilter('new');
  const { busy, run, note } = useAction();
  const open = id ? list.data?.find(p => p.id === id) : undefined;
  const move = (p: Product, by: number) => run(async () => {
    const ids = list.data!.map(x => x.id), at = ids.indexOf(p.id);
    ids.splice(at, 1); ids.splice(Math.max(0, at + by), 0, p.id);
    await call('PUT', '/v1/shop/products/order', { ids });
    await list.refresh();
  });
  return (
    <>
      <div className="panel wares">
        <Say title={t('Products')} action={<button onClick={() => go('/products?new=1')}>{icons.plus}{t('Add a product')}</button>}>{list.data?.length ? many(list.data.length, 'One product. Press it to change it.', '{n} products. Press one to change it.') : t('What you add here appears on the selling page, in the same order.')}</Say>
        <Load state={list}>
          {list.data?.length === 0 && <div className="empty first"><p>{t('In a hurry? Take a few examples for this kind of shop, then change names and prices.')}</p><div className="row"><button className="plain onraise" disabled={busy} onClick={() => void run(async () => { await addSamples(shop.category); await list.refresh(); })}>{t('Add examples')}</button></div></div>}
          {note}
          <ul className="tiles" aria-label={t('Products')}>{list.data?.map(p => <li key={p.id}><button className={`tile ${p.id === id ? 'selected' : ''}`} onClick={() => go(`/products/${p.id}`)}><Picture of={p.picture} name={p.name} /><span className="name">{p.name}</span><span className="amount">{money(p.price_minor)}</span></button></li>)}</ul>
        </Load>
      </div>
      {(open || adding) && <Edit key={open?.id ?? 'new'} product={open} onSaved={list.refresh} onMove={open && list.data!.length > 1 ? by => void move(open, by) : undefined} />}
    </>
  );
}

function Edit({ product, onSaved, onMove }: { product?: Product; onSaved: () => Promise<void>; onMove?: (by: number) => void }) {
  const { shop } = useShop();
  const [name, setName] = useState(product?.name ?? ''), [price, setPrice] = useState(product ? money(product.price_minor) : '');
  const [picture, setPicture] = useState(product?.picture ?? null);
  const [removing, setRemoving] = useState(false);
  const file = useRef<HTMLInputElement>(null), first = useRef<HTMLInputElement>(null);
  const { busy, run, note } = useAction();
  const submit = (e: FormEvent) => {
    e.preventDefault();
    void run(async () => {
      const minor = parseMoney(price);
      if (!minor) throw new Error(t('Enter a price such as 45 or 99.50.'));
      const body = { name: name.trim(), price_minor: minor, picture };
      if (product) { await call('PUT', `/v1/shop/products/${product.id}`, body); await onSaved(); return t('Saved.'); }
      await post('/v1/shop/products', body);
      await onSaved();
      setName(''); setPrice(''); setPicture(null); first.current?.focus(); // The next one can be typed at once.
      return t('{name} is on the selling page. Add the next one, or close this.', { name: body.name });
    });
  };
  const photo = (f: File) => run(async () => { const { picture } = await post<{ picture: string }>('/v1/shop/photos', await smaller(f, 640)); setPicture(picture); });
  const drawings = Object.entries(art).sort(([, a], [, b]) => Number(b.for === shop.category) - Number(a.for === shop.category));
  return (
    <section aria-labelledby="detail" className="panel detail">
      <Top id="detail" name={product ? product.name : t('New product')} to="/products" back={t('Close')} />
      <form className="fields product" onSubmit={submit}>
        <div className="full look"><Picture of={picture} name={name || '?'} /><div className="row"><button type="button" className="plain" disabled={busy} onClick={() => file.current!.click()}>{icons.picture}{t('Take or choose a photo')}</button>{picture && <button type="button" className="link" onClick={() => setPicture(null)}>{t('No picture')}</button>}</div>
          <input ref={file} type="file" accept="image/*" hidden aria-label={t('Photo of the product')} onChange={e => { const f = e.target.files?.[0]; e.target.value = ''; if (f) void photo(f); }} /></div>
        <label className="full">{t('Name')}<input ref={first} autoFocus={!product} required maxLength={80} value={name} placeholder={t('Mango sticky rice')} onChange={e => setName(e.target.value)} /></label>
        <label className="full">{t('Price in baht')}<input required inputMode="decimal" value={price} placeholder="120" onChange={e => setPrice(e.target.value)} /></label>
        <fieldset className="full"><legend>{t('Or use a drawing')}</legend><div className="drawings">{drawings.map(([id]) => <button key={id} type="button" aria-pressed={picture === `art:${id}`} title={nameOfArt(id)} aria-label={nameOfArt(id)} onClick={() => { setPicture(`art:${id}`); if (!name.trim()) setName(nameOfArt(id)); }}><Picture of={`art:${id}`} name="" /></button>)}</div></fieldset>
        <button className="large" disabled={busy}>{product ? t('Save') : t('Add')}</button>
      </form>
      {note}
      {product && <div className="row">
        {onMove && <><button className="plain" disabled={busy} onClick={() => onMove(-1)}>{t('Move forward')}</button><button className="plain" disabled={busy} onClick={() => onMove(1)}>{t('Move back')}</button></>}
        {removing ? <><button className="danger plain" disabled={busy} onClick={() => void run(async () => { await call('DELETE', `/v1/shop/products/${product.id}`); await onSaved(); go('/products'); })}>{t('Yes, stop selling it')}</button><button className="link" onClick={() => setRemoving(false)}>{t('Keep as is')}</button></> : <button className="danger plain" onClick={() => setRemoving(true)}>{t('Stop selling it')}</button>}
      </div>}
      {product && <p className="caption">{t('Receipts that are already written keep the old name and price.')}</p>}
    </section>
  );
}
