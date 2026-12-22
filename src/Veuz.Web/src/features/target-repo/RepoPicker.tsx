import { useState, type FormEvent } from 'react';
import { cloneTargetRepo, openTargetRepo, type TargetRepo } from './targetRepoApi';

type PickerMode = 'open' | 'clone';

interface RepoPickerProps {
  /** Called once a local repo is opened or a remote repo is cloned. */
  onRepoOpened: (repo: TargetRepo) => void;
  /** When provided, renders a Close button so users can dismiss the switcher. */
  onClose?: () => void;
}

export function RepoPicker({ onRepoOpened, onClose }: RepoPickerProps) {
  const [mode, setMode] = useState<PickerMode>('open');
  const [localPath, setLocalPath] = useState('');
  const [cloneUrl, setCloneUrl] = useState('');
  const [destinationPath, setDestinationPath] = useState('');
  const [submitting, setSubmitting] = useState(false);
  const [error, setError] = useState<string | null>(null);

  function switchMode(nextMode: PickerMode) {
    setMode(nextMode);
    setError(null);
  }

  async function runSubmit(action: () => Promise<TargetRepo>, fallbackMessage: string) {
    setSubmitting(true);
    setError(null);
    try {
      const repo = await action();
      onRepoOpened(repo);
    } catch (err: unknown) {
      setError(err instanceof Error ? err.message : fallbackMessage);
    } finally {
      setSubmitting(false);
    }
  }

  async function handleOpenSubmit(event: FormEvent<HTMLFormElement>) {
    event.preventDefault();
    const trimmed = localPath.trim();
    if (!trimmed) {
      setError('Enter the path to a local git repository.');
      return;
    }

    await runSubmit(() => openTargetRepo(trimmed), 'Failed to open repository.');
  }

  async function handleCloneSubmit(event: FormEvent<HTMLFormElement>) {
    event.preventDefault();
    const trimmedUrl = cloneUrl.trim();
    const trimmedDest = destinationPath.trim();
    if (!trimmedUrl) {
      setError('Enter a git repository URL.');
      return;
    }
    if (!trimmedDest) {
      setError('Enter a destination directory path.');
      return;
    }

    await runSubmit(() => cloneTargetRepo(trimmedUrl, trimmedDest), 'Failed to clone repository.');
  }

  return (
    <div className="repo-picker__backdrop" role="presentation">
      <section
        className="repo-picker panel"
        role="dialog"
        aria-modal="true"
        aria-labelledby="repo-picker-title"
      >
        <div className="repo-picker__header">
          <div>
            <h2 id="repo-picker-title" className="repo-picker__title">
              Open Target Repo
            </h2>
            <p className="repo-picker__subtitle">
              Choose a local git repository or clone one from a URL. Session state is stored outside the repo.
              Only open trusted repositories. MSBuild and analyzers can run code during analysis.
            </p>
          </div>
          {onClose ? (
            <button type="button" className="button" onClick={onClose} aria-label="Close Repo Picker">
              Close
            </button>
          ) : null}
        </div>

        <div className="repo-picker__tabs" role="tablist" aria-label="Repository source">
          <button
            type="button"
            role="tab"
            className="repo-picker__tab"
            aria-selected={mode === 'open'}
            onClick={() => switchMode('open')}
          >
            Open Local Repo
          </button>
          <button
            type="button"
            role="tab"
            className="repo-picker__tab"
            aria-selected={mode === 'clone'}
            onClick={() => switchMode('clone')}
          >
            Clone from URL
          </button>
        </div>

        {error ? (
          <p className="repo-picker__error" role="alert">
            {error}
          </p>
        ) : null}

        {mode === 'open' ? (
          <form className="repo-picker__form" onSubmit={(event) => void handleOpenSubmit(event)} noValidate>
            <div className="field">
              <label htmlFor="open-repo-path" className="field__label">
                Repository path
              </label>
              <input
                id="open-repo-path"
                className="field__input"
                type="text"
                value={localPath}
                onChange={(event) => setLocalPath(event.target.value)}
                placeholder="/path/to/my-repo"
                autoComplete="off"
                spellCheck={false}
              />
            </div>
            <div className="repo-picker__actions">
              <button type="submit" className="button button--primary" disabled={submitting}>
                {submitting ? 'Opening…' : 'Open repo'}
              </button>
            </div>
          </form>
        ) : (
          <form className="repo-picker__form" onSubmit={(event) => void handleCloneSubmit(event)} noValidate>
            <div className="field">
              <label htmlFor="clone-repo-url" className="field__label">
                Repository URL
              </label>
              <input
                id="clone-repo-url"
                className="field__input"
                type="text"
                value={cloneUrl}
                onChange={(event) => setCloneUrl(event.target.value)}
                placeholder="https://github.com/org/repo.git"
                autoComplete="off"
                spellCheck={false}
              />
            </div>
            <div className="field">
              <label htmlFor="clone-destination-path" className="field__label">
                Destination path
              </label>
              <input
                id="clone-destination-path"
                className="field__input"
                type="text"
                value={destinationPath}
                onChange={(event) => setDestinationPath(event.target.value)}
                placeholder="/path/to/clones/repo"
                autoComplete="off"
                spellCheck={false}
              />
            </div>
            <div className="repo-picker__actions">
              <button type="submit" className="button button--primary" disabled={submitting}>
                {submitting ? 'Cloning…' : 'Clone repo'}
              </button>
            </div>
          </form>
        )}
      </section>
    </div>
  );
}
