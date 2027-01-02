import { art } from '../art';
import { language } from '../i18n';

const drawings: Record<string, (typeof art)[keyof typeof art]> = art;
export const nameOfArt = (key: string) => drawings[key]?.[language()] ?? key;

/** A photo that the shop took, one of our drawings, or the first letter. The name always stands beside it, so it is not read aloud. */
export function Picture({ of, name, className = '' }: { of: string | null | undefined; name: string; className?: string }) {
  const [kind, id = ''] = (of ?? '').split(':');
  if (kind === 'photo') return <img className={`picture ${className}`} src={`/v1/photos/${id}`} alt="" loading="lazy" decoding="async" />;
  const drawn = kind === 'art' ? drawings[id] : undefined;
  if (drawn) return <svg className={`picture ${className}`} viewBox="0 0 64 64" aria-hidden="true">{drawn.draw}</svg>;
  return <span className={`picture letter ${className}`} aria-hidden="true">{[...name.replace(/^[เแโใไ]/, '')][0]?.toUpperCase()}</span>;
}
