import { useEffect, useRef } from 'react';
import { useStage } from '../stage';
import { go } from '../ui';
import { World } from './world';

/** Some browsers call it fast although the processor does it all. The name tells. */
function onProcessor(context: WebGL2RenderingContext) {
  const plain = String(context.getParameter(context.RENDERER)), more = plain === 'WebKit WebGL' ? context.getExtension('WEBGL_debug_renderer_info') : null;
  return /swiftshader|llvmpipe|softpipe|software|basic render/i.test(more ? String(context.getParameter(more.UNMASKED_RENDERER_WEBGL)) : plain);
}

export default function Town() {
  const host = useRef<HTMLDivElement>(null);
  const world = useRef<World>(null);
  const stage = useStage();
  const latest = useRef(stage);
  latest.current = stage;
  useEffect(() => {
    // Asked for here and not by three.js, which would report a missing WebGL as an error. Without it the page keeps its plain sky.
    const attempt = (fast: boolean) => {
      const canvas = document.createElement('canvas');
      const context = canvas.getContext('webgl2', { antialias: fast, alpha: true, powerPreference: 'low-power', failIfMajorPerformanceCaveat: fast });
      return context && { canvas, context, light: !fast || onProcessor(context) };
    };
    // Without a graphics card the processor draws, and the work on the page needs it more. Such a town is kept simple.
    const got = attempt(true) ?? attempt(false);
    if (!got) return;
    const { canvas, context, light } = got;
    host.current!.append(canvas);
    const w = new World(host.current!, canvas, context, light, go);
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
