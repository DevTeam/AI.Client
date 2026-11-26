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
  const messages = new Map();
  const tools = new Map();
  let plan = null;
  let busy = false;
  let failures = [];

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

  function contentText(content) {
    if (!Array.isArray(content)) return "";
    return content
      .map(block => block && block.content && typeof block.content.text === "string" ? block.content.text : "")
      .filter(text => text.length > 0)
      .join("\n\n");
  }

  function agentText(update) {
    const id = update.messageId || "agent";
    let node = messages.get(id);
    if (!node) {
      node = element("div", "message agent", "");
      messages.set(id, node);
      append(node);
    }
    node.textContent += update.content && update.content.text ? update.content.text : "";
    log.scrollTop = log.scrollHeight;
  }

  function toolCall(update) {
    let entry = tools.get(update.toolCallId);
    if (!entry) {
      const node = element("div", "tool");
      const head = element("div");
      const title = element("span", "title", update.title || "Tool");
      const state = element("span", "state");
      const body = element("pre");
      body.hidden = true;
      head.append(title, state);
      node.append(head, body);
      entry = { node, title, state, body };
      tools.set(update.toolCallId, entry);
      append(node);
    }
    if (update.title) entry.title.textContent = update.title;
    if (update.status) {
      entry.state.textContent = update.status.replace("_", " ");
      entry.node.className = "tool " + update.status;
    }
    if (update.content) {
      const text = contentText(update.content);
      entry.body.textContent = text;
      entry.body.hidden = text.length === 0;
    }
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
        append(element("div", "message user", event.text));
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
        if (event.stopReason === "cancelled") note("Stopped.");
        break;
      case "status":
        status.textContent = event.text;
        break;
      case "session":
        note("New chat in " + event.directory);
        drawSettings(event.result);
        break;
      case "error":
        failure(event);
        break;
      case "settings":
        drawSettings(event.settings);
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
        tools.clear();
        plan = null;
        failures = [];
        drawSettings(null);
        break;    }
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

  function submit() {
    const text = input.value;
    if (busy || text.trim().length === 0) return;
    input.value = "";
    window.aiClientSend(text);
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

  window.aiChat = { receive };
  input.focus();
})();
