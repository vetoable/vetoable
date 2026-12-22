// The story's ending (scene 5): what it takes in a .NET app - the one registration line on the shop's own EF Core context
// and the shop's real $500 rule - and one way to ask for access. "Try to break it →" is the footer's button.
import { CodeBlock } from '../components/Code';
import { REQUEST_ACCESS_URL } from '../copy';

export function Setup() {
  return (
    <section className="inside setup" aria-labelledby="setup-title">
      <h2 id="setup-title">Try this in your .NET app</h2>
      <p>Register Vetoable once, on your own EF Core context. Your code stays as it is.</p>
      <CodeBlock name="setup" mark="vetoable" around={1} />
      <p>The $500 rule is a small class of the shop’s own: one person approves up to $500, two above.</p>
      {/* The $500 rule the caption names: the shop's own policy class (QA pass 6, P20). */}
      <CodeBlock name="policy" mark="rule" />
      <p className="unchanged">
        <code>RefundService.cs</code> — unchanged.
      </p>
      <p className="setup-cta">
        <a className="btn" href={REQUEST_ACCESS_URL}>
          Request access
        </a>
      </p>
    </section>
  );
}
