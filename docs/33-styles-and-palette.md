# Styles and palette

Status: Accepted, mandatory. Applies to every change to the web UI: `src/AI.Web/wwwroot/css/app.css` (the only stylesheet; scoped `*.razor.css` files are not loaded), inline `style` attributes in Razor components, and styles set from `src/AI.Web/wwwroot/js`.

## Regulation

These rules are binding for every contributor, human or model. A change that breaks one of them is incomplete, whatever else it achieves.

### Must

1. Every value of the properties below is a token from the [token layers](#token-layers), a `color-mix()` of tokens, or one of the listed exceptions:

   | Property | Allowed value |
   | --- | --- |
   | `color`, `background`, `background-color`, `border-color`, `outline-color`, `fill`, `stroke`, `caret-color`, colours inside `border`, `outline`, gradients | `var(--color-*)`; `transparent`, `currentColor`, `inherit` |
   | `box-shadow`, `filter: drop-shadow()` | `var(--shadow-*)`, optionally followed by a ring built from tokens (`0 0 0 2px var(--color-accent)`) |
   | Backdrop and scrim backgrounds | `var(--color-scrim*)` |
   | `border-radius` | `var(--radius-*)`, `var(--chat-card-*-radius)`, `50%` for a circle, `inherit`, `0`; `1px`–`2px` only for elements smaller than `.6rem` (hairlines, tracks, legend swatches) |
   | `font-family` | `var(--font-sans)`, `var(--font-mono)`, `inherit` |
   | `font-size` (also inside the `font` shorthand) | `var(--font-size-*)`, `var(--message-font-size)`, `em` relative to the parent, `inherit` |
   | `z-index` of anything positioned against the viewport or floating over other components | `var(--z-*)` |
   | `transition` durations and easings of hover, press and state changes | `var(--duration-*)`, `var(--ease-emphasized)`, keywords `ease`, `ease-out`, `ease-in`, `linear` |

2. Pick the token by role, using the tables below ([colour](#choosing-a-colour), [shadow](#choosing-a-shadow), [layer](#stacking-layers), [motion](#motion)), not by the value that looks closest.
3. Status words use the `-text` status tokens; the bare `--color-danger`, `--color-warning`, `--color-success` are for icons, dots and bars.
4. A selector or script that means "a light theme" covers both light themes (see [Themes](#themes)).
5. A new token is added only when no existing role fits. It gets a role comment, it is defined for the dark base and the light family at once (and for darkblue, gray and lightgray when they differ), and it is added to the tables in this document in the same change.
6. A change to `--color-bg` of a theme updates `chromeColors` in `js/theme.js` and `WindowBackgroundBrush` in `AI.Desktop/App.axaml`; a change to its `--color-bg`, card surface, `--color-text` or `--color-border` updates its `--theme-swatch-*` tokens.

### Must not

- Write a hex, `rgb()`, `hsl()` or named colour (`white`, `black`, …) outside the token blocks at the top of `app.css`.
- Write a new shadow, radius, font size, font stack, global `z-index` or interaction duration as a literal, even once, even "close to" an existing token.
- Add a scoped `*.razor.css` file, a `<style>` block, or a second stylesheet.
- Set colour, font, shadow, radius or `z-index` from an inline `style` attribute or from JavaScript. Inline styles and scripts set only runtime geometry (`width`, `height`, `left`, `top`, `transform`, `flex-grow`) and component custom properties (`--count`, `--swatch`, `--branch-depth`, `--row-color`, …).
- Change a value inside a theme block to fix one component. Fix the component's choice of token instead.
- Copy a token value into a component rule to tweak it; derive with `color-mix()` from the token.

### Exceptions

Only these places may keep literal values:

- The token blocks at the top of `app.css`.
- Self-contained illustrations whose colours are part of the drawing: the guide's ghost cursor (`.ghost-cursor*`).
- `z-index` 1–25 for stacking inside one component or inside a component's own stacking context.
- Durations of choreographed animations that scripts wait for: the guide, the ghost cursor, sidebar and drawer entry and exit, pulses, spinners and the in-progress text sheen (`.text-sheen`, `.live-text.is-writing`) (see [Motion](#motion)).
- The nudge of a blocked send (`.composer-setup-hint.is-nudged`): a short shake that is a gesture, not a state change, and is off under reduced motion. An indicator that says work goes on is not off under reduced motion: it answers Settings → Appearance → Animations only (see [Motion](#motion)).
- Durations of indicators whose motion follows data: the context ring, animated counts, progress bars and the countdowns of timed prompts, guide steps and the automatic resume after a restart.
- `em` font sizes inside markdown and code, and the `clamp()` headings of the host gate and hero.
- The `--swatch*` properties Settings → Appearance writes inline on a saved theme's card, on the studio's palette strip and on its starter backgrounds (`Components/CustomThemeSettings.razor`). They show a theme other than the one in force, so no token can carry them; the values are a stored palette produced by the engine or a seed the engine is about to receive, and a stored value passes the colour parser before it reaches the attribute.
- The `--swatch` property on a colour swatch of an `ask_user` question (`Components/PromptColorField.razor`). The colour is the model's answer data, not part of the interface: it is what the person is choosing, so no token can carry it. The Host and the card both pass it through `IUserPromptInputs.Normalize`, which accepts only `#rrggbb`, before it reaches the attribute.
- The `--color-*` properties `js/theme.js` writes inline from a saved user theme. The palette is produced by the engine in `src/AI.Contracts/Themes`, not written by hand, and it has to reach the page before the stylesheet is read so a user theme never flashes the preset underneath it. `--corner-scale` already works this way. The written set is bounded: a role outside `ThemeToken.All` is never applied, and the roles that say what something means (`--color-unread`, `--color-brand`, `--color-generating`, the accent, the diffs, the context layers) are refused on both sides — see [Themes](#themes).

A new exception is added to this list in the same change, with its reason.

### Before finishing a change

- Search the changed lines for `#`, `rgb(`, `hsl(`, `px` shadows, `font-size:`, `border-radius:`, `z-index:`, `ms`/`s` durations and `font-family:`; each match is a token or a listed exception.
- Check the change in a dark and a light theme, and with a non-blue accent.
- If a token was added, it is in this document.

## Token layers

| Layer | Tokens | Where defined |
| --- | --- | --- |
| Fonts | `--font-sans`, `--font-mono` | First `:root` block |
| Font sizes | `--font-size-2xs` (.65rem), `-xs` (.7rem), `-sm` (.75rem), `-md` (.8rem), `-base` (.85rem), `-lg` (.9rem), `-xl` (1rem), `-2xl` (1.15rem), `-3xl` (1.35rem); `--message-font-size` for message text | First `:root` block. Sizes in `em` (relative to the parent) and the hero's `clamp()` headings stay as written. |
| Corner radii | `--radius-2xs` (.2rem), `-xs` (.3rem), `-sm` (.4rem), `-md` (.5rem), `-lg` (.65rem), `-xl` (.85rem), `-2xl` (1rem), `-3xl` (1.5rem), `--radius-pill` | First `:root` block; all but the pill are multiplied by `--corner-scale` (Settings → Corner roundness). A circle stays `50%`. |
| Palette | `--color-*` | Theme blocks, and a user theme's resolved palette (see [User themes](#user-themes)) |
| Accent swatches | `--accent-swatch-*` | Shared across families (blue, sky, cyan, teal, mint, green, lime, yellow, amber, orange, coral, rose, pink, fuchsia, purple, indigo). See `src/AccentCatalog.cs`. Accent block; also the colours the Settings picker paints and the hues of the context-window layers |
| Theme swatches | `--theme-swatch-<preset>-bg`, `-surface`, `-text`, `-border` | Theme swatch block; the colours a preset's card in Settings → Appearance paints. They mirror the preset's theme block and change together with it |
| Elevation | `--shadow-xs`, `-sm`, `-md`, `-lg`, `-xl`, `--shadow-drawer-start`, `--shadow-drawer-end` | Elevation block; scaled per theme by `--shadow-scale` |
| Backdrops | `--color-scrim`, `--color-scrim-soft`, `--color-scrim-faint` | Elevation block; scaled per theme by `--scrim-scale` |
| Stacking layers | `--z-*` | Stacking block |
| Motion | `--duration-fast` (120ms), `--duration-base` (160ms), `--duration-slow` (200ms), `--ease-emphasized` | Motion block |

## Themes

The dark theme is the complete base on `:root`; every other theme inherits from it and declares only what it changes:

```
dark (base) ─┬─ darkblue    surfaces, fills, text and borders shifted towards blue
             ├─ gray        surfaces, fills and borders lifted to neutral grey
             └─ light family (light, lightgray)
                  └─ lightgray   surfaces, fills and borders pulled to grey, faint text a step darker
```

A selector that means "a light theme" names the family attribute js/theme.js puts on `<html>`, `:root[data-theme-family="light"]`, not the preset names. A user's own light theme carries the same attribute, so the light-family rules reach it too. Script that needs the same answer reads the computed `color-scheme` of `<html>` instead of comparing theme names (see the Mermaid configuration in `index.html`).

Accent and status colours belong to the accent the user picked. They are written once per family, so switching between themes of one family never recolours them. Blue is hand-tuned in the theme blocks; every other accent derives all `--color-accent-*` tokens from its swatch, once for the dark family and once for the light family.

`--color-unread` and `--color-brand` are the exceptions: they keep the blue accent's `-strong` value under every accent, so an unseen result and the startup screen look the same whatever accent the user picked.

The browser chrome colour in `js/theme.js` and the window background in `AI.Desktop/App.axaml` mirror `--color-bg` of each theme and change together with it.

### User themes

Settings → Appearance also offers themes a person builds. A theme is a few seeds — a background colour, a family, a contrast level and a saturation level — and every colour role is derived from them by `ThemePalette` in `src/AI.Contracts/Themes`, in Oklch, solved against the contrast ratios the presets in this file carry. The resolved palette is stored with the theme, and `js/theme.js` writes it to `<html>` as inline `--color-*` properties before the stylesheet is read, under `data-theme="custom"` and the theme's own `data-theme-family`.

- `ThemeToken.All` lists the roles a theme controls and `ThemeToken.Reserved` the roles it must keep, each with a reason; a test reads this file and fails on a `--color-*` token that is in neither list. A role a theme may not repaint is the accent it derives from, or a mark whose colour carries a meaning: `--color-unread`, `--color-brand`, `--color-generating`, the user bubble, the diff backgrounds, the search highlight and the context layers.
- A generated palette must hold the ratios in `ThemePalette.TextTarget` (4.5:1) for text on the page and on a filled row, and say so in the studio when a background cannot carry them. A ratio this file promises for a pair a theme does not control is not the theme's to keep.
- A new role added to a theme block needs a decision in `ThemeToken` in the same change, the same way a new token needs its row here.

A theme is stored as `CustomTheme` in the same place as the other client preferences (`ai-client.settings`, field `customThemes`) and is listed in Settings → Appearance as a card beside the presets. Presets and saved themes are one radio group, so exactly one card is selected: while a saved theme paints the page no preset looks chosen, and clicking any preset leaves the saved theme. It keeps the seeds it was built from **and** the palette they produced, and that stored palette is what the page applies; the engine is not run again on load. Two consequences follow, and both are deliberate: an update to the engine never repaints a saved theme, and a theme written by a newer build still paints, because the page only reads colour values.

- `CustomTheme.Family` is spelled `dark` or `light` because it is handed to `js/theme.js` as it stands, where it becomes `<html data-theme-family>`. A .NET-side `ThemeFamily` enum would depend on how the serializer spells it.
- Every saved theme is built by `CustomTheme.Create`, which runs the seeds through `ThemePalette`; nothing writes a palette by hand. The studio (`Components/CustomThemeSettings.razor`) paints a candidate the person is still choosing under the same script entry as a saved one, and that candidate is never stored: the preview id is not a theme id. The studio is a disclosure, unfolded on the theme in use and by `New theme`, and folded while a preset paints the page.
- A saved theme keeps its own accent (`CustomTheme.Accent`), the presets share `ClientSettings.Accent`. The accent is not part of the palette, so a theme still cannot repaint the accent roles; it only names which swatch goes with it. Switching to a theme brings its accent back, the accent picker changes the accent of whatever paints the page, and a new theme is saved with the accent on the page. A theme saved before themes kept an accent has none and follows the presets'. `js/theme.js` reads the same answer on load, so the accent does not flash either.
- A chat builds and changes themes through `app_theme` and the `settings-create-theme` and `settings-improve-theme` skills (see [17-app-tools.md](17-app-tools.md#app_theme)). It takes the same seeds and the window runs the same engine, so a theme from a chat and one from the studio are indistinguishable.
- Choosing a preset, deleting the theme in use and closing the studio all hand `null` to `applyCustomTheme`, which removes the inline `--color-*` properties. Without that removal the preset would be painted underneath a palette that is no longer the choice, because inline properties outrank the stylesheet.

## Choosing a colour

| Need | Token |
| --- | --- |
| Page, panels, cards | `--color-bg-sunken` < `--color-bg-inset` < `--color-bg` < `--color-surface` < `--color-surface-raised` |
| Text fields | `--color-input-bg` |
| Rows, chips, buttons at rest / hovered / pressed | `--color-fill`, `--color-fill-hover`, `--color-fill-active`; `-strong`, `-stronger` for emphasis |
| An element over more than one surface | `--color-overlay-*` |
| Text by importance | `--color-text-strong` > `--color-text` > `-secondary` > `-muted` > `-subtle` > `-faint`; `-disabled` only for placeholders and disabled controls |
| Borders | `--color-border-subtle` < `--color-border` < `-strong` < `-stronger`; `-translucent` over images and mixed surfaces |
| Links, interactive icons, focus outlines | `--color-accent` |
| Accent fills, rings, progress | `--color-accent-strong` |
| Softer accent text, words on accent tints | `--color-accent-text` on `--color-accent-bg*` |
| Solid accent block | `--color-accent-fill` under `--color-on-accent` |
| The glint under a reply that has just landed: a gesture of completion, not a mark to clear | `--color-accent` (its hairline: a 30% `color-mix` of it) |
| Unseen results: unread dots, counts, history markers | `--color-unread` (always blue, independent of the accent) |
| The application's own blue: the startup progress bar | `--color-brand` (always blue, independent of the accent) |
| A run in progress: the ring dot, the dashed underline below the branch count, the dashed history marker | `--color-generating` (neutral grey in every theme; the shape, not the colour, sets it apart) |
| Status icons and dots | `--color-danger`, `--color-warning`, `--color-success` |
| Status words | `--color-danger-text`, `--color-warning-text`, `--color-success-text` |
| Status tints and borders | `--color-danger-bg*`, `--color-danger-border*`, `--color-success-border` |
| Send button of the composer, which sends and stops the turn: a primary action wearing the accent the person picked | `--color-accent-fill` under `--color-on-accent` (hover and press: a mix of the fill towards `--color-text-strong`) |
| An inverted block: a surface turned against the page, as the answer row's send arrow | `--color-inverse*` under `--color-on-inverse` |

A one-off tint is `color-mix(in srgb, var(--color-…) N%, transparent)` over an existing token rather than a new literal.

### Colours a person gives a project, a chat or a branch

The sidebar's context menus offer one row of the accent swatches (`Components/SwatchPicker.razor`) for a project, a chat and a branch, plus an entry that takes the colour off. A branch keeps a colour of its own; it never takes its chat's.

- The stored value is the swatch's name, one of `AccentSwatch.All` in `AI.Domain/Common`. The domain refuses any other value, so a stored document can never name a colour the palette does not have, and the sidebar's `SwatchColor` maps a name to `var(--accent-swatch-…)` before it reaches a style.
- The custom property is `--row-color` on the row's mark — the project's tile, a chat's or a branch's icon wrapper — and on the project's name in a Recents row. It is a component property, like `--swatch`: the rules that use it mix it into a token, and no rule paints the raw swatch.
  - A chat's or a branch's icon is drawn in `currentColor`, so its colour is `color-mix(in srgb, var(--row-color) 70%, var(--color-text-strong))`. The swatches are drawn for a white background: at full strength they measure 3.0–4.0:1 on the sidebar (worst: light grey), which reads as a disabled control. Lifting them part-way towards `--color-text-strong`, the way `--color-accent` lifts the swatch it derives from, is what makes a painted row read as a colour at rest.
  - The share is 70% because it is the best both families allow: lifting further washes the hue out in the light themes, where `--color-text-strong` is nearly black, and lowering it dims the dark ones, where it is white. The minimum contrast for every swatch on all five themes is 4.5:1.
  - A project's tile mixes the swatch into `--color-fill-strong` — 45% at rest — so the letter stays `--color-text-strong` on it (6.2:1 or better) and the tile is still clearly unlike the plain grey one.
  - The open project's row is already the accent's, so its tile goes further: 76% of the swatch, which leaves at least 4.5:1 for the letter and still tells a painted project from an unpainted one. The colour is not overridden there: a person's colour wins over the row's accent.
  - The fold chevron that stands in for the tile while the row is pointed at or focused (`.project-expand-toggle`) carries the project's `--row-color` and wears the tile's own tints — 45% at rest and 76% on the open row — so hovering or opening a coloured project never replaces its colour with the default fill or the accent.
  - A Recents row names its project after the title, and a coloured project wears its swatch on that name as well: `color-mix(in srgb, var(--row-color) 40%, var(--color-text-strong))`. The name is text on a row that can be hovered or open, so its share is lower than the icon's: at 40% the worst pair — pink on the open accent tint in the grey theme — is 4.95:1, every swatch still differs from the quiet default by 1.8:1 or more, and no swatch drops below 4.5:1 on the sidebar, a hovered row or an open row in any theme and with any accent. A project without a colour leaves the name at `--color-text-faint`.
  - The mark keeps its status dot in the status colour above the same corner, so a run's state and a person's colour never fight for one place.
- A row with no colour gets no property, and therefore no rule: these rules key on `[style*="--row-color"]`.

## Choosing a shadow

| Element | Token |
| --- | --- |
| Switch thumb, selected segment | `--shadow-xs` |
| Tooltip, floating button, drag ghost | `--shadow-sm` |
| Menu, popover, dropdown list | `--shadow-md` |
| Toast, guide step, card that floats on its own | `--shadow-lg` |
| Modal dialog | `--shadow-xl` |
| Drawer from the start / end edge | `--shadow-drawer-start` / `--shadow-drawer-end` |

A ring (focus, selection, a 1px hairline) is not elevation and is written where it is used; it can be combined with an elevation token: `box-shadow: var(--shadow-lg), 0 0 0 1px …`.

Backdrops: `--color-scrim` behind a modal, `--color-scrim-soft` behind the phone drawer, `--color-scrim-faint` behind side drawers.

## Stacking layers

Anything that floats above the page takes a `--z-*` layer, from the bottom up:

| Layer | Value | Used by |
| --- | --- | --- |
| `--z-menu-backdrop`, `--z-menu`, `--z-menu-raised` | 29, 30, 31 | Menus and their click-catching backdrops; `-raised` for a menu or tooltip opened over another menu |
| `--z-drawer-scrim`, `--z-drawer`, `--z-modal` | 39, 40, 40 | Phone sidebar, widget rail, ordinary modals |
| `--z-side-panel-backdrop`, `--z-side-panel` | 44, 45 | Settings, permissions, archive and other right-hand drawers; a page of a drawer (import, export, a picker) stacks inside it |
| `--z-floating` | 50 | Toasts and lists that must clear every drawer and modal |
| `--z-review`, `--z-review-popover` | 100, 110 | Review workspace and its comment editor |
| `--z-guide-trail` … `--z-guide-cursor`, `--z-drag`, `--z-tooltip` | 999–1003 | Application guide, drag ghost, tooltips |
| `--z-system` | 10000 | Restart notice |

A number is still right for stacking inside one component (a badge over its icon, a resizer over its panel); such values stay at 1–7, and a component that positions its own menu inside a stacking context (the widget rail, the branch picker) keeps its local values too.

## Motion

Hover, press and state transitions take `--duration-fast` for colour and opacity, `--duration-base` for small movement, `--duration-slow` for expanding and sliding panels; `--ease-emphasized` is for things that arrive. A `visibility 0s linear …` delay that hides an element after it slides away uses the same token as the slide. Longer choreography (the guide, the ghost cursor, drawer entry and exit, pulses and spinners) keeps its own timing, because scripts wait for it (`js/appGuide.js`, `js/navigationCue.js`, `js/drawerTransitions.js`).

**Settings → Appearance → Animations** (`ClientSettings.AnimationsEnabled`, on by default) turns all of it off on this client. `js/theme.js` puts `data-animations="false"` on the root, and one rule at the top of `app.css` takes every animation and transition duration and delay to zero, with `!important` so no component rule wins; zero rather than `none`, so elements land in their end state and the `animationend`/`transitionend` events scripts wait for still fire. A component needs no rule of its own for it. A script that moves things itself (the Web Animations API, smooth scrolling, a FLIP glide) checks the same attribute beside `prefers-reduced-motion`, as `js/appGuide.js`, `js/navigationCue.js`, `js/drawerTransitions.js`, `js/chatListDrag.js` and `js/reviewWorkspace.js` do. The exceptions are the motions that are themselves the sign that work goes on — the in-progress sheen, the activity line's letter decode (`js/textMorph.js`) and the pulses and spinners of a running state (the host and local-model dots, the sidebar skeleton, the jump-to-latest dot, a running branch, timeline row or schedule, the model and unfinished-chat spinners, the critical context ring) — and the controls' feedback on the person's own hand: they answer `data-animations` alone, never the system preference, so a person who leaves Windows animations off still sees them. An indicator whose loop ends on a frame that would read wrong (a pulse ending faint, a bar ending outside its track) also names `animation: none` there. `MotionPreferenceTests` holds both halves of the rule.
