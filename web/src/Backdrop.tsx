import { Component, Suspense, lazy, type ReactNode } from 'react';

// Loaded on its own, after the page: the console is usable before the town is there, and also without it.
const Town = lazy(() => import('./town/Town'));

class Optional extends Component<{ children: ReactNode }, { failed: boolean }> {
  override state = { failed: false };
  static getDerivedStateFromError() { return { failed: true }; }
  override render() { return this.state.failed ? null : this.props.children; }
}
/** Mounted once, behind everything, so that moving between pages moves the camera and not the town. */
export const Backdrop = () => <div className="backdrop" aria-hidden="true"><Optional><Suspense><Town /></Suspense></Optional></div>;
