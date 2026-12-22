// The console section of the Lessons package. Vetoable serves this file from the package's assembly; the console imports it
// once and shows <lessons-page> in the section and <lessons-used> on a card whose run used a lesson.
class LessonsPage extends HTMLElement {
  async connectedCallback() {
    const answer = await fetch('/vetoable/lessons/list', { credentials: 'same-origin' });
    const lessons = answer.ok ? await answer.json() : [];
    const list = document.createElement('ul');
    for (const lesson of lessons) {
      const item = document.createElement('li');
      item.textContent = `${lesson.action}: ${lesson.text}${lesson.off ? ' (switched off)' : ''}`;
      list.append(item);
    }
    this.replaceChildren(list);
  }
}
customElements.define('lessons-page', LessonsPage);

class LessonsUsed extends HTMLElement {
  set refs(refs) { this.textContent = refs.length === 1 ? 'Used 1 lesson' : `Used ${refs.length} lessons`; }
}
customElements.define('lessons-used', LessonsUsed);
