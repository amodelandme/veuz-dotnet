import type { OnboardingStatus } from './sessionApi';

interface OnboardingBannerProps {
  onboarding: OnboardingStatus;
  busy: boolean;
  onStartOnboarding: () => void;
}

export function OnboardingBanner({ onboarding, busy, onStartOnboarding }: OnboardingBannerProps) {
  if (!onboarding.isGreenfield) {
    return null;
  }

  return (
    <div className="panel onboarding-banner" role="region" aria-label="Greenfield onboarding">
      <div className="onboarding-banner__copy">
        <strong className="onboarding-banner__title">Greenfield Target Repo detected</strong>
        <p className="onboarding-banner__text">
          No <code>AGENTS.md</code> or <code>CLAUDE.md</code> found. Run the bundled onboarding Skill to
          interview you about this repo and generate a tailored <code>AGENTS.md</code> in place.
        </p>
      </div>
      <button
        type="button"
        className="button button--primary"
        disabled={busy}
        onClick={onStartOnboarding}
      >
        Start onboarding
      </button>
    </div>
  );
}
