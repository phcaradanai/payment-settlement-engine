import { useEffect, useRef } from 'react';
import { useStage } from '../stage';
import { go } from '../ui';
import { World } from './world';

export default function Town() {
  const host = useRef<HTMLDivElement>(null);
  const world = useRef<World>(null);
  const stage = useStage();
  const latest = useRef(stage);
  latest.current = stage;
  useEffect(() => {
    // Asked for here and not by three.js, which would report a missing WebGL as an error. Without it the page keeps its plain sky.
    const canvas = document.createElement('canvas');
    const context = canvas.getContext('webgl2', { antialias: true, alpha: true, powerPreference: 'low-power' });
    if (!context) return;
    host.current!.append(canvas);
    const w = new World(host.current!, canvas, context, go);
    world.current = w;
    w.update(latest.current);
    canvas.dataset.ready = 'yes';
    const lost = (e: Event) => { e.preventDefault(); canvas.style.visibility = 'hidden'; };
    const back = () => { canvas.style.visibility = ''; w.wake(500); };
    const seen = () => { if (!document.hidden) w.wake(500); };
    canvas.addEventListener('webglcontextlost', lost); canvas.addEventListener('webglcontextrestored', back); document.addEventListener('visibilitychange', seen);
    return () => { document.removeEventListener('visibilitychange', seen); world.current = null; w.dispose(); canvas.remove(); };
  }, []);
  useEffect(() => { world.current?.update(stage); }, [stage]);
  return <div ref={host} className="town" />;
}
