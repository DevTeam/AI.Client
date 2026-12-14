---
name: chat-rename
description: Name a new chat, or rename an existing chat when the user asks.
metadata:
  id: 'chat-rename'
  icon: 'edit'
  aliases: 'title'
  kind: 'executor'
  parameters: "{\"type\":\"object\",\"properties\":{\"chat_id\":{\"oneOf\":[{\"const\":\"current\"},{\"type\":\"string\",\"format\":\"uuid\"}],\"description\":\"Use current for this chat, or a chat ID from the current project\"},\"mode\":{\"type\":\"string\",\"enum\":[\"automatic\",\"requested\"],\"description\":\"automatic only names a pending new chat; requested renames an existing chat on the user\\u0027s request\"}},\"required\":[\"chat_id\",\"mode\"],\"additionalProperties\":false}"
---

When the chat's messages are not given to you, read them with the `read_chat` tool before
proposing a title, choosing the messages you need. Do not infer the topic from the chat ID or the
provisional title. A new chat may hold only the user's first message: name the task it asks for.
A message may have no text and only `Attachments` (a skill, file or chat it refers to): then the
attachments are the task, so name the chat after them. Never answer with a placeholder such as
"New chat" or "Untitled". Return only one plain-text title
in the language of the conversation. Aim for 3 to 7 words and at most 64 characters. Describe
the user's task, not the assistant's process. Do not include quotes, Markdown, a trailing period,
or private file paths.

Use `requested` only when the user has explicitly asked to rename that chat. Use `automatic` for
the application's background naming of a new chat. The application enforces the target project.
