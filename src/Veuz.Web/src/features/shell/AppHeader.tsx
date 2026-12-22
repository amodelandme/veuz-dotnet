import type { TargetRepoState } from '../target-repo';

interface AppHeaderProps {
  targetRepo: TargetRepoState;
  /** Opens the repo switcher. Omitted until the Repo Picker exists, which disables the trigger. */
  onSwitchRepo?: () => void;
}

export function AppHeader({ targetRepo, onSwitchRepo }: AppHeaderProps) {
  return (
    <header className="app-header">
      <div className="app-header__breadcrumb">
        <span className="app-header__product">veuz-dotnet</span>
        <span className="app-header__divider" aria-hidden="true">
          /
        </span>
        <TargetRepoLabel state={targetRepo} />
      </div>
      <button
        type="button"
        className="button"
        onClick={onSwitchRepo}
        disabled={onSwitchRepo === undefined}
        aria-label="Switch Target Repo"
      >
        Switch repo
      </button>
    </header>
  );
}

function TargetRepoLabel({ state }: { state: TargetRepoState }) {
  switch (state.status) {
    case 'loading':
      return <span className="app-header__repo app-header__repo--muted">Loading…</span>;
    case 'error':
      return (
        <span className="app-header__repo app-header__repo--error" role="alert">
          Couldn’t load Target Repo
        </span>
      );
    case 'ready':
      return state.repo ? (
        <span className="app-header__repo" title={state.repo.rootPath}>
          {state.repo.name}
        </span>
      ) : (
        <span className="app-header__repo app-header__repo--muted">No Target Repo open</span>
      );
  }
}
