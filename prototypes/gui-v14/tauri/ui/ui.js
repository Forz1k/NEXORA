"use strict";
const status = document.querySelector("#status");
const nav = document.querySelector("nav");
const title = document.querySelector("h1");
const desc = document.querySelector("#description");
const items = document.querySelector("#items");
const section = document.querySelector("main");
const invoke = window.__TAURI__?.core?.invoke;
function node(tag, value) { const result = document.createElement(tag); result.textContent = value; return result; }
function render(page) {
  title.textContent = page.title;
  desc.textContent = page.summary;
  items.replaceChildren(...page.items.map(row => {
    const card = document.createElement("article");
    card.append(node("h2", row.label), node("strong", row.value), node("p", row.detail));
    return card;
  }));
  [...nav.children].forEach(button => button.setAttribute("aria-current", button.dataset.page === page.id ? "page" : "false"));
}
async function start() {
  if (!invoke) throw new Error("This is an embedded Tauri UI, not a standalone web page.");
  const {fixture, qa} = await invoke("snapshot");
  if (fixture.schema !== "nexora.gui.fixture.v14" || fixture.pages.length !== 6) throw new Error("Fixture contract mismatch.");
  status.textContent = fixture.scope;
  for (const page of fixture.pages) {
    const button = node("button", page.title);
    button.type = "button";
    button.dataset.page = page.id;
    button.addEventListener("click", () => render(page));
    nav.append(button);
  }
  render(fixture.pages[0]);
  section.setAttribute("aria-busy","false");
  if (qa) {
    const visited = [];
    for (const [i, button] of [...nav.children].entries()) {
      button.focus();
      button.click();
      await new Promise(resolve => requestAnimationFrame(() => requestAnimationFrame(resolve)));
      if (document.activeElement !== button || title.textContent !== fixture.pages[i].title ||
          items.children.length !== fixture.pages[i].items.length || section.scrollWidth > section.clientWidth + 2)
        throw new Error("Rendered page did not satisfy focus, data or layout checks.");
      visited.push(button.dataset.page);
    }
    await invoke("complete_research", {visited});
  } else {
    await new Promise(resolve => requestAnimationFrame(() => requestAnimationFrame(resolve)));
    if (nav.children.length !== 6 || title.textContent !== fixture.pages[0].title ||
        items.children.length !== fixture.pages[0].items.length || section.getAttribute("aria-busy") !== "false") {
      throw new Error("Initial research page is not ready.");
    }
    await invoke("report_gui_ready");
  }
}
start().catch(error => { status.textContent = String(error); section.setAttribute("aria-busy","false"); });
