import { GITHUB_URL, QUICKSTART_URL } from '../copy';

/** The two calls to action. Never more than two. */
export function Ctas() {
  return (
    <span className="ctas">
      <a className="btn" href={GITHUB_URL} target="_blank" rel="noreferrer">
        ★ Star on GitHub
      </a>
      <a className="btn" href={QUICKSTART_URL} target="_blank" rel="noreferrer">
        Add it to your app →
      </a>
    </span>
  );
}
