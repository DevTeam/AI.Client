// The chat page of the AI Client view. Java hands it events through window.aiChat.receive and it
// calls back through the aiClient* functions the view registers. Text is always set as text, never
// as markup: everything here comes from an agent.
(function () {
  "use strict";

  const log = document.getElementById("log");
  const input = document.getElementById("input");
  const send = document.getElementById("send");
  const stop = document.getElementById("stop");
  const status = document.getElementById("status");
  const settings = document.getElementById("settings");
  const contextRow = document.getElementById("context");
  const noticeRow = document.getElementById("notices");
  // The notices on screen, so the same one is not drawn twice; a dismissed one may come back.
  const notices = new Set();
  const openInClient = document.getElementById("openInClient");
  const messages = new Map();
  const messageTexts = new Map();
  const tools = new Map();
  let plan = null;
  let busy = false;
  let failures = [];
  // What the person added to the next message: files, directories and selections, as Java sent them.
  // Each has an id the view gave it, so the page never has to tell two items apart by their text.
  let context = [];

  // --- Theme ----------------------------------------------------------------------------------
  // The view says which theme the workbench is in before the page is loaded and again whenever the
  // Eclipse theme changes, so the chat follows the IDE rather than the operating system. Opened on
  // its own — in a browser, while the page is being worked on — nothing says, so the system's own
  // preference is the answer, and a change of it is followed live.
  function applyTheme(theme) {
    if (theme === "dark" || theme === "light") document.documentElement.dataset.theme = theme;
  }

  function preferredTheme() {
    const asked = new URL(location.href).searchParams.get("theme");
    if (asked === "dark" || asked === "light") return asked;
    return window.matchMedia("(prefers-color-scheme: dark)").matches ? "dark" : "light";
  }

  applyTheme(preferredTheme());
  window.matchMedia("(prefers-color-scheme: dark)").addEventListener?.("change", () => {
    if (!document.documentElement.dataset.themeSet) applyTheme(preferredTheme());
  });

  function element(tag, className, text) {
    const node = document.createElement(tag);
    if (className) node.className = className;
    if (text !== undefined && text !== null) node.textContent = text;
    return node;
  }

  function append(node) {
    const atBottom = log.scrollHeight - log.scrollTop - log.clientHeight < 40;
    log.appendChild(node);
    if (atBottom) log.scrollTop = log.scrollHeight;
  }

  function note(text, className) {
    append(element("div", "note" + (className ? " " + className : ""), text));
  }

  /**
   * A line about something that is not a failure and that the person may be able to fix in a setting: the
   * 1C:EDT tools are missing because Workmate's own MCP server is off. It goes above the composer, follows
   * the theme like every other part of the page, and carries the one action that helps.
   */
  function notice(text) {
    if (!text || notices.has(text)) return;
    notices.add(text);
    const line = element("div", "notice");
    line.append(element("span", "notice-text", text));
    const settings = element("button", "notice-action", "Workmate settings");
    settings.type = "button";
    settings.addEventListener("click", () => {
      window.aiClientWorkmateSettings();
      line.remove();
      notices.delete(text);
    });
    line.append(settings);
    const dismiss = element("button", "notice-dismiss", "Dismiss");
    dismiss.type = "button";
    dismiss.addEventListener("click", () => {
      line.remove();
      notices.delete(text);
    });
    line.append(dismiss);
    noticeRow.append(line);
  }

  function contentText(content) {
    if (!Array.isArray(content)) return "";
    return content
      .map(block => block && block.content && typeof block.content.text === "string" ? block.content.text : "")
      .filter(text => text.length > 0)
      .join("\n\n");
  }

  // --- Markdown -------------------------------------------------------------------------------
  // An answer is Markdown, but it is written by a model: every part of it is set as text, built into
  // DOM nodes here instead of as markup, so nothing it contains can become an element or run. A link
  // shows its target without being followed: the page never reaches the network.

  /** The inline spans of one line or block: code, bold, italic and links. */
  function renderInline(text) {
    const out = document.createDocumentFragment();
    let pending = "";
    let i = 0;
    const flush = () => {
      if (pending.length > 0) {
        out.append(document.createTextNode(pending));
        pending = "";
      }
    };
    while (i < text.length) {
      const char = text[i];
      if (char === "`") {
        const end = text.indexOf("`", i + 1);
        if (end > i + 1) {
          flush();
          out.append(element("code", null, text.slice(i + 1, end)));
          i = end + 1;
          continue;
        }
      }
      if (char === "*") {
        // A marker only opens when the text follows at once and only closes before text: `3 * 4` and
        // `* star *` are arithmetic and punctuation, not emphasis.
        const marker = text.startsWith("**", i) ? "**" : "*";
        const bodyStart = i + marker.length;
        const end = text[bodyStart] !== " " ? text.indexOf(marker, bodyStart) : -1;
        if (end > bodyStart && text[end - 1] !== " " && text[end + marker.length] !== marker[0]) {
          flush();
          const node = element(marker === "**" ? "strong" : "em");
          node.append(renderInline(text.slice(bodyStart, end)));
          out.append(node);
          i = end + marker.length;
          continue;
        }
      }
      if (char === "[") {
        const label = text.indexOf("](", i);
        const end = label > i ? text.indexOf(")", label + 2) : -1;
        if (label > i && end > label) {
          flush();
          const link = element("span", "link", text.slice(i + 1, label));
          link.title = text.slice(label + 2, end);
          out.append(link);
          i = end + 1;
          continue;
        }
      }
      pending += char;
      i++;
    }
    flush();
    return out;
  }

  /**
   * The blocks of an answer: fenced code, headings, lists, quotes, rules and paragraphs. An unfinished
   * fence is rendered as code to the end, which is what a streamed answer looks like for a moment.
   */
  function renderMarkdown(text) {
    const root = document.createDocumentFragment();
    const lines = String(text).split("\n");
    let paragraph = [];
    let i = 0;
    const flushParagraph = () => {
      if (paragraph.length === 0) return;
      const node = element("p");
      node.append(renderInline(paragraph.join("\n")));
      root.append(node);
      paragraph = [];
    };

    while (i < lines.length) {
      const line = lines[i];
      const fence = /^\s*```\s*(\S*)\s*$/.exec(line);
      if (fence) {
        flushParagraph();
        const body = [];
        i++;
        while (i < lines.length && !/^\s*```\s*$/.test(lines[i])) {
          body.push(lines[i]);
          i++;
        }
        if (i < lines.length) i++;
        const pre = element("pre");
        pre.append(element("code", null, body.join("\n")));
        root.append(pre);
        continue;
      }

      if (/^\s*$/.test(line)) {
        flushParagraph();
        i++;
        continue;
      }

      const heading = /^\s{0,3}(#{1,6})\s+(.*?)\s*#*\s*$/.exec(line);
      if (heading) {
        flushParagraph();
        const node = element("h" + Math.min(heading[1].length, 4));
        node.append(renderInline(heading[2]));
        root.append(node);
        i++;
        continue;
      }

      // A table is a row of cells, the row of dashes under it that says so, and the rows below.
      const tableHead = /^\s{0,3}\|(.+)\|\s*$/.exec(line);
      const tableRule = i + 1 < lines.length ? /^\s{0,3}\|?[\s:-]*-[\s:|-]*\|?\s*$/.exec(lines[i + 1]) : null;
      if (tableHead && tableRule && lines[i + 1].includes("-")) {
        flushParagraph();
        const cells = row => {
          const inner = row.trim().replace(/^\|/, "").replace(/\|$/, "");
          return inner.split("|").map(cell => cell.trim());
        };
        // The dashes say where each column asks to be lined up; the text itself stays the model's.
        const alignments = cells(lines[i + 1]).map(cell => {
          const left = cell.startsWith(":");
          const right = cell.endsWith(":");
          return left && right ? "center" : right ? "right" : left ? "left" : "";
        });
        const table = element("table");
        const thead = element("thead");
        const headRow = element("tr");
        cells(line).forEach((cell, column) => {
          const node = element("th", alignments[column] ? "align-" + alignments[column] : null);
          node.append(renderInline(cell));
          headRow.append(node);
        });
        thead.append(headRow);
        table.append(thead);
        i += 2;
        const body = element("tbody");
        while (i < lines.length && /^\s{0,3}\|.*\|\s*$/.test(lines[i])) {
          const row = element("tr");
          cells(lines[i]).forEach((cell, column) => {
            // The first column is the row's name, so it stays at the start whatever the dashes say.
            const alignment = column > 0 ? alignments[column] : "";
            const node = element("td", alignment ? "align-" + alignment : null);
            node.append(renderInline(cell));
            row.append(node);
          });
          body.append(row);
          i++;
        }
        table.append(body);
        root.append(table);
        continue;
      }

      if (/^\s{0,3}([-*_])\s*(?:\1\s*){2,}$/.test(line)) {
        flushParagraph();
        root.append(element("hr"));
        i++;
        continue;
      }

      if (/^\s{0,3}>\s?/.test(line)) {
        flushParagraph();
        const body = [];
        while (i < lines.length && /^\s{0,3}>\s?/.test(lines[i])) {
          body.push(lines[i].replace(/^\s{0,3}>\s?/, ""));
          i++;
        }
        const quote = element("blockquote");
        quote.append(renderInline(body.join(" ")));
        root.append(quote);
        continue;
      }

      const bullet = /^\s{0,4}[-*+]\s+(.*)$/.exec(line);
      const numbered = /^\s{0,4}(\d{1,3})[.)]\s+(.*)$/.exec(line);
      if (bullet || numbered) {
        flushParagraph();
        const ordered = numbered !== null;
        const list = element(ordered ? "ol" : "ul");
        const start = ordered ? Number(numbered[1]) : 0;
        if (ordered && start !== 1) list.start = start;
        while (i < lines.length) {
          const item = ordered ? /^\s{0,4}(\d{1,3})[.)]\s+(.*)$/.exec(lines[i]) : /^\s{0,4}[-*+]\s+(.*)$/.exec(lines[i]);
          if (!item) break;
          // A line indented under an item belongs to it: it is the same text, on its own line.
          const parts = [ordered ? item[2] : item[1]];
          i++;
          while (i < lines.length && /^\s{2,}\S/.test(lines[i]) && !/^\s{0,4}([-*+]|\d{1,3}[.)])\s+/.test(lines[i])) {
            parts.push(lines[i].trim());
            i++;
          }
          const entry = element("li");
          entry.append(renderInline(parts.join(" ")));
          list.append(entry);
        }
        root.append(list);
        continue;
      }

      paragraph.push(line.replace(/^\s+/, ""));
      i++;
    }
    flushParagraph();
    return root;
  }

  // A drawn answer is kept whole so the next piece can be added to it, and the drawing waits for a
  // moment of quiet: an answer arrives in pieces, a fenced block or a list is only right once the piece
  // it was cut in has come, and drawing every piece again would cost time quadratic in the answer.
  const pendingText = new Set();
  let redrawScheduled = false;

  function redraw() {
    redrawScheduled = false;
    for (const id of pendingText) {
      const node = messages.get(id);
      if (node) node.replaceChildren(renderMarkdown(messageTexts.get(id) || ""));
    }
    pendingText.clear();
    log.scrollTop = log.scrollHeight;
  }

  function agentText(update) {
    const id = update.messageId || "agent";
    if (!messages.has(id)) {
      messages.set(id, element("div", "message agent"));
      messageTexts.set(id, "");
      append(messages.get(id));
    }
    messageTexts.set(id, (messageTexts.get(id) || "") + (update.content && update.content.text ? update.content.text : ""));
    pendingText.add(id);
    if (!redrawScheduled) {
      redrawScheduled = true;
      // Not requestAnimationFrame: it does not tick while the page is not being painted, and the
      // answer would then stay undrawn until something else asked for a frame.
      setTimeout(redraw, 16);
    }
  }

  /** Draws what is still waiting, before a turn ends or the page is cleared. */
  function flushText() {
    if (redrawScheduled) redraw();
  }

  function toolCall(update) {
    let entry = tools.get(update.toolCallId);
    if (!entry) {
      const node = element("div", "tool");
      const head = element("div");
      const title = element("span", "title", update.title || "Tool");
      const state = element("span", "state");
      const links = element("div", "links");
      // A call that names no file keeps the row out of the layout until it does.
      links.hidden = true;
      const body = element("pre");
      body.hidden = true;
      head.append(title, state);
      node.append(head, links, body);
      entry = { node, title, state, links, body, locations: [], diffs: [] };
      tools.set(update.toolCallId, entry);
      append(node);
    }
    if (update.title) entry.title.textContent = update.title;
    if (update.status) {
      entry.state.textContent = update.status.replace("_", " ");
      entry.node.className = "tool " + update.status;
    }
    // Locations arrive with the call and again with its result, which may add the files it changed.
    if (Array.isArray(update.locations)) {
      const seen = new Set(entry.locations.map(location => location.path + "#" + (location.line || "")));
      for (const location of update.locations) {
        if (!location || typeof location.path !== "string" || location.path.length === 0) continue;
        const key = location.path + "#" + (location.line || "");
        if (!seen.has(key)) {
          seen.add(key);
          entry.locations.push(location);
        }
      }
      drawLinks(entry);
    }
    if (update.content) {
      const text = contentText(update.content);
      entry.body.textContent = text;
      entry.body.hidden = text.length === 0;
      entry.diffs = diffsOf(text);
      drawLinks(entry);
    }
  }

  /**
   * The row under a call's title: one link per file it touched, and one comparison per change it made.
   * It is drawn whole from both lists, because a result may replace the locations a call came with.
   */
  function drawLinks(entry) {
    entry.links.replaceChildren();
    for (const location of entry.locations) {
      const link = element("button", "link", location.path + (location.line ? ":" + location.line : ""));
      link.type = "button";
      link.title = "Open " + location.path + (location.line ? " at line " + location.line : "");
      link.addEventListener("click", () => window.aiClientOpen(location.path, location.line ? String(location.line) : null));
      entry.links.append(link);
    }
    for (const diff of entry.diffs) {
      const button = element("button", "link", diff.path ? "Compare " + diff.path : "Compare the change");
      button.type = "button";
      button.title = "Show the file before and after this call in the compare editor";
      button.addEventListener("click", () =>
        // A diff without a path of its own belongs to the file the call named first.
        window.aiClientCompare(diff.path || (entry.locations[0] ? entry.locations[0].path : null), diff.text));
      entry.links.append(button);
    }
    entry.links.hidden = entry.locations.length === 0 && entry.diffs.length === 0;
  }

  /** The fenced diff blocks of a result: what a call changed, which the compare editor can show. */
  function diffsOf(text) {
    const diffs = [];
    const pattern = /```diff\n([\s\S]*?)(?:\n)?```/g;
    let found;
    while ((found = pattern.exec(text)) !== null) {
      const body = found[1].trimEnd();
      // The header names the file; a diff without one still belongs to the call's own locations.
      const header = /^\+\+\+\s+(\S+)/m.exec(body) || /^---\s+(\S+)/m.exec(body);
      diffs.push({ path: header ? header[1].replace(/^[ab]\//, "") : null, text: body });
    }
    return diffs;
  }

  function showPlan(entries) {
    if (!plan) {
      plan = element("div", "plan");
      plan.append(element("div", "title", "Plan"), element("ol"));
      append(plan);
    }
    const list = plan.querySelector("ol");
    list.replaceChildren(...(entries || []).map(entry => element("li", entry.status, entry.content)));
  }

  // An error is a card of its own: title, message, what to do next, and the details folded away.
  // Nothing here is markup: every part comes from an agent or from Java and is set as text.
  function failure(event) {
    const card = element("div", "failure " + (event.kind || "turn"));
    card.setAttribute("role", "alert");
    card.append(element("div", "title", event.title || "Something went wrong"));
    if (event.text) card.append(element("div", "text", event.text));
    if (event.hint) card.append(element("div", "hint", event.hint));

    const details = (event.details || []).filter(line => typeof line === "string" && line.length > 0);
    if (details.length > 0) {
      const fold = element("details");
      fold.append(element("summary", null, "Details"));
      const body = element("pre");
      body.textContent = details.join("\n");
      fold.append(body);
      card.append(fold);
    }

    const buttons = element("div", "buttons");
    if (event.retry) {
      const retry = element("button", "primary", "Retry");
      retry.type = "button";
      retry.addEventListener("click", () => {
        // The turn is sent again, so this card and the failed message it follows make room for it.
        card.remove();
        failures = failures.filter(item => item !== card);
        window.aiClientRetry();
      });
      buttons.append(retry);
    }
    const dismiss = element("button", null, "Dismiss");
    dismiss.type = "button";
    dismiss.addEventListener("click", () => {
      card.remove();
      failures = failures.filter(item => item !== card);
    });
    buttons.append(dismiss);
    card.append(buttons);

    failures.push(card);
    append(card);
    return card;
  }

  // A question card: one control per property of the agent's flat form schema. Properties are named
  // by position (q1, q2, …) with _other for a typed answer, _from and _to for a range, so the answer
  // is built by the same rule and the agent gets back exactly the keys it sent.
  function question(event) {
    const card = element("div", "question");
    card.setAttribute("role", "alertdialog");
    card.append(element("div", "title", event.message || "The agent asks"));

    const fields = {};
    const properties = (event.requestedSchema && event.requestedSchema.properties) || {};
    const form = element("form", "fields");
    for (const [key, property] of Object.entries(properties)) {
      if (!property || typeof property !== "object") continue;
      fields[key] = field(form, key, property);
    }
    card.append(form);

    const buttons = element("div", "buttons");
    const send = element("button", "primary", "Answer");
    send.type = "button";
    send.addEventListener("click", () => {
      const content = {};
      for (const [key, control] of Object.entries(fields)) {
        const value = control.value();
        if (value !== null && value !== "") content[key] = value;
      }
      settle("accept", content);
    });
    const decline = element("button", null, "Let the agent decide");
    decline.type = "button";
    decline.addEventListener("click", () => settle("decline", null));
    buttons.append(send, decline);
    card.append(buttons);

    // One answer per card: whichever button is pressed, the controls stop taking input.
    function settle(action, content) {
      card.querySelectorAll("input,select,textarea,button").forEach(node => { node.disabled = true; });
      card.classList.add("answered");
      window.aiClientAnswer(event.id, action, content === null ? null : JSON.stringify(content));
    }

    form.addEventListener("submit", submitted => { submitted.preventDefault(); send.click(); });
    append(card);
    return card;
  }

  /** One control for one schema property, and a reader that gives the value back in the wire's shape. */
  function field(form, key, property) {
    const row = element("div", "field");
    form.append(row);
    const title = property.title || key;
    const description = property.description || "";
    const label = element("label", null, title);
    label.htmlFor = "f-" + key;
    row.append(label);

    // A choice list is either on the property or, for several choices, on the array's items.
    const choices = Array.isArray(property.enum) ? property.enum
      : property.type === "array" && property.items && Array.isArray(property.items.enum) ? property.items.enum
      : null;
    if (choices) {
      // A list of choices: a select for one, checkboxes for several.
      if (property.type === "array") {
        const boxes = [];
        for (const value of choices) {
          const item = element("label", "choice");
          const box = element("input");
          box.type = "checkbox";
          box.value = value;
          item.append(box, element("span", null, value));
          row.append(item);
          boxes.push(box);
        }
        if (description) row.append(element("div", "description", description));
        return { value: () => {
          const chosen = boxes.filter(box => box.checked).map(box => box.value);
          return chosen.length === 0 ? null : chosen;
        } };
      }
      const select = element("select");
      select.id = "f-" + key;
      const none = element("option", null, "Choose…");
      none.value = "";
      select.append(none);
      for (const value of choices) {
        const option = element("option", null, value);
        option.value = value;
        select.append(option);
      }
      row.append(select);
      if (description) row.append(element("div", "description", description));
      return { value: () => select.value };
    }

    if (property.type === "number") {
      const input = element("input");
      input.type = "number";
      input.id = "f-" + key;
      if (typeof property.minimum === "number") input.min = property.minimum;
      if (typeof property.maximum === "number") input.max = property.maximum;
      row.append(input);
      if (description) row.append(element("div", "description", description));
      return { value: () => {
        const text = input.value.trim();
        return text === "" ? null : Number(text);
      } };
    }

    // Free text: a box for a short answer, an area for one that may hold paths, one per line.
    const multiline = /one per line/.test(description) || (typeof property.description === "string" && property.description.includes("\n"));
    const input = element(multiline ? "textarea" : "input");
    if (multiline) input.rows = 3;
    input.id = "f-" + key;
    row.append(input);
    if (description) row.append(element("div", "description", description));
    return { value: () => input.value.trim() };
  }

  function permission(event) {
    const card = element("div", "permission");
    const title = event.toolCall && event.toolCall.title ? event.toolCall.title : "The agent asks for permission";
    card.append(element("div", "title", title));
    const details = contentText(event.toolCall && event.toolCall.content);
    if (details) card.append(element("pre", null, details));
    const buttons = element("div", "buttons");
    for (const option of event.options || []) {
      const button = element("button", option.allows ? "primary" : null, option.name);
      button.type = "button";
      button.addEventListener("click", () => {
        buttons.querySelectorAll("button").forEach(item => { item.disabled = true; });
        button.textContent = "✓ " + option.name;
        window.aiClientPermission(event.id, option.id);
      });
      buttons.append(button);
    }
    card.append(buttons);
    append(card);
  }

  function update(value) {
    switch (value.sessionUpdate) {
      case "agent_message_chunk":
        agentText(value);
        break;
      case "tool_call":
      case "tool_call_update":
        toolCall(value);
        break;
      case "plan":
        showPlan(value.entries);
        break;
      default:
        // Commands, modes and options come with the next increment of the view.
        break;
    }
  }

  function removeLastUserMessage() {
    const last = [...log.querySelectorAll(".message.user")].pop();
    if (last) last.remove();
  }

  function setBusy(value) {
    busy = value;
    send.disabled = value;
    stop.hidden = !value;
    status.textContent = value ? "Working…" : "";
  }

  function receive(json) {
    const event = JSON.parse(json);
    switch (event.type) {
      case "user":
        plan = null;
        showUserMessage(event.text, event.context);
        break;
      case "update":
        update(event.update || {});
        break;
      case "permission":
        permission(event);
        break;
      case "question":
        question(event);
        break;
      case "busy":
        setBusy(event.value === true);
        break;
      case "turnEnd":
        // The last piece of the answer is drawn now rather than a moment later: the turn is over.
        flushText();
        if (event.stopReason === "cancelled") note("Stopped.");
        break;
      case "status":
        status.textContent = event.text;
        break;
      case "session":
        note("New chat in " + event.directory);
        drawSettings(event.result);
        // Where the chat is in AI Client's own window; an agent that does not say leaves the action out.
        openInClient.hidden = !event.openUrl;
        break;
      case "error":
        failure(event);
        break;
      case "settings":
        drawSettings(event.settings);
        break;
      case "context":
        // The view added a file, a directory or a selection to the next message.
        setContext(event.items);
        break;
      case "notice":
        // Something worth knowing that is not a failure: a feature waiting for a setting.
        notice(event.text);
        break;
      case "theme":
        // Set by the view, so a later change of the system's preference leaves it alone.
        document.documentElement.dataset.themeSet = "true";
        applyTheme(event.value);
        break;
      case "retry":
        // The message is sent again: its bubble is drawn once more with the new turn, and the
        // cards of the failed attempt are gone.
        failures.forEach(card => card.remove());
        failures = [];
        removeLastUserMessage();
        break;
      case "reset":
        log.replaceChildren();
        messages.clear();
        messageTexts.clear();
        pendingText.clear();
        redrawScheduled = false;
        tools.clear();
        plan = null;
        failures = [];
        setContext([]);
        openInClient.hidden = true;
        drawSettings(null);
        break;
    }
  }

  /**
   * The session's settings as selectors above the composer: the approval mode and every configuration
   * option the agent offers (the model, the reasoning level). They are drawn from the session's own answer,
   * so an agent that offers nothing leaves the row hidden instead of showing empty selectors.
   */
  function drawSettings(result) {
    const controls = [];
    const modes = result && result.modes;
    if (modes && Array.isArray(modes.availableModes) && modes.availableModes.length > 0) {
      controls.push({
        id: "mode",
        kind: "mode",
        name: "Approval",
        // The current mode explains itself; each option carries its own explanation in the list.
        description: (modes.availableModes.find(mode => mode.id === modes.currentModeId) || {}).description,
        current: modes.currentModeId,
        values: modes.availableModes.map(mode => ({ value: mode.id, name: mode.name, description: mode.description }))
      });
    }
    const options = result && Array.isArray(result.configOptions) ? result.configOptions : [];
    for (const option of options) {
      if (!option || option.type !== "select" || !Array.isArray(option.options)) continue;
      // The agent repeats the approval mode as an option; the modes above are the same setting, so it is
      // drawn once. This also covers an agent that offers the mode only as an option.
      if (option.id === "mode" && controls.some(control => control.id === "mode")) continue;
      controls.push({
        id: option.id,
        kind: option.id === "mode" ? "mode" : "option",
        name: option.name || option.id,
        description: option.description,
        current: option.currentValue,
        values: option.options
      });
    }

    settings.replaceChildren();
    if (controls.length === 0) {
      settings.hidden = true;
      return;
    }
    for (const control of controls) {
      const field = element("label", "setting");
      field.append(element("span", "name", control.name));
      const select = element("select");
      select.id = "setting-" + control.id;
      select.title = control.description || control.name;
      for (const value of control.values) {
        const option = element("option", null, value.name || value.value);
        option.value = value.value;
        if (value.description) option.title = value.description;
        if (value.value === control.current) option.selected = true;
        select.append(option);
      }
      // A changed setting is sent to the agent, which answers with the settings as they now are; until
      // then the selector shows what the person picked.
      select.addEventListener("change", () => window.aiClientChoose(control.kind, control.id, select.value));
      field.append(select);
      settings.append(field);
    }
    settings.hidden = false;
  }

  // --- Context ---------------------------------------------------------------------------------
  // What the person added to the message from the editor or the Project Explorer: the view sends an
  // item for each, and the row above the composer shows them as chips that can be taken back. The
  // item is Java's object as it came, so what the page shows is what the message will carry.
  function setContext(items) {
    context = items || [];
    contextRow.replaceChildren();
    for (const [index, item] of context.entries()) {
      const chip = element("span", "chip");
      chip.append(element("span", "chip-name", chipText(item)));
      chip.title = item.path || item.name || "";
      const remove = element("button", "chip-remove", "\u00d7");
      remove.type = "button";
      remove.setAttribute("aria-label", "Remove " + chipText(item));
      remove.addEventListener("click", () => setContext(context.filter((_, at) => at !== index)));
      chip.append(remove);
      contextRow.append(chip);
    }
    contextRow.hidden = context.length === 0;
  }

  /** A chip says what was added and where in it: the file with its line, or the selection's range. */
  function chipText(item) {
    const name = item.name || item.path || "Item";
    if (item.kind === "selection") return name + (item.line ? ":" + item.line : "") + " (selection)";
    if (!item.line) return name;
    return name + ":" + item.line + (item.endLine && item.endLine !== item.line ? "-" + item.endLine : "");
  }

  /** The bubble of a message the person sent, with what it carried besides its text. */
  function showUserMessage(text, items) {
    const bubble = element("div", "message user");
    if (text) bubble.append(element("div", "text", text));
    if (items && items.length > 0) {
      const row = element("div", "context sent");
      for (const item of items) row.append(element("span", "chip", chipText(item)));
      bubble.append(row);
    }
    append(bubble);
  }

  function submit() {
    const text = input.value;
    // A selection or a file on its own is a message: the text may be empty then.
    if (busy || (text.trim().length === 0 && context.length === 0)) return;
    const items = context;
    input.value = "";
    setContext([]);
    // The items travel as a JSON string, so no object of the page crosses the bridge as script.
    window.aiClientSend(text, JSON.stringify(items));
  }
  document.getElementById("composer").addEventListener("submit", event => {
    event.preventDefault();
    submit();
  });
  input.addEventListener("keydown", event => {
    if (event.key === "Enter" && !event.shiftKey) {
      event.preventDefault();
      submit();
    }
  });
  stop.addEventListener("click", () => window.aiClientCancel());
  document.getElementById("newChat").addEventListener("click", () => window.aiClientNewChat());
  openInClient.addEventListener("click", () => window.aiClientOpenInClient());

  window.aiChat = { receive };
  input.focus();
})();
