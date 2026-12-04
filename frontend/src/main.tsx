import { Component, StrictMode } from 'react';
import type { ReactNode } from 'react';
import { createRoot } from 'react-dom/client';
import { host } from './host';
import './styles.css';
import { layout } from './state/actions';
import { get } from './state/store';
import { App } from './ui/App';
import { screenRect } from './ui/geometry';

class Boundary extends Component<{ children: ReactNode }, { error: Error | null }> {
  state = { error: null as Error | null };
  static getDerivedStateFromError(error: Error) {
    return { error };
  }
  render() {
    if (!this.state.error) return this.props.children;
    return (
      <div className="center">
        <h1>Something went wrong in the designer</h1>
        <p className="pre">{this.state.error.message}</p>
        <p className="muted">The report file is not affected.</p>
        <button type="button" className="btn primary" onClick={() => this.setState({ error: null })}>Continue</button>
      </div>
    );
  }
}

// For support: the state behind the page, from the developer tools.
Object.assign(window, { rdlc: { state: get, layout, host, screenRect } });

if (host.kind === 'vscode') document.body.classList.add('vscode');
createRoot(document.getElementById('root')!).render(
  <StrictMode>
    <Boundary>
      <App />
    </Boundary>
  </StrictMode>,
);
