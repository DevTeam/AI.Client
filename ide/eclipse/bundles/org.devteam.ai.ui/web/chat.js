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
        break;
      case "error":
        failure(event);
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
        break;
    }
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
