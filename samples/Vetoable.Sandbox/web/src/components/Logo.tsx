/** The V-check mark from the landing page: a dark proposal and a magenta approval. Colours follow the theme. */
export function Logo() {
  return (
    <svg className="mark" viewBox="0 0 51 40" aria-hidden="true">
      <path className="i" d="M0 11.5h12.5L22 28.7 15.6 40z" />
      <path className="a" d="M37.8 0h12.3L28.3 40H15.6z" />
    </svg>
  );
}

/** The wordmark: "Veto" in ink, "able" in magenta, as on the site. */
export function Wordmark() {
  return (
    <span className="wordmark">
      Veto<span className="able">able</span>
    </span>
  );
}
