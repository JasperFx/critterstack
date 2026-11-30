# Keyboard shortcuts

A plan page on a 200-card release train is mostly "find what needs me, open it, act on it". Every step of that loop has a key, so you can drive a plan without the mouse.

Press <kbd>?</kbd> on any page to see every shortcut. The list is generated from the same table the keys run from, so it is always current. The ⌨ button in the top bar opens it too, and every button on a card names its key in its tooltip.

![The shortcuts overlay](/screenshots/shortcuts.jpg)
*The <kbd>?</kbd> overlay: every shortcut, grouped as on this page.*

The keys borrow from tools you already know: <kbd>j</kbd> / <kbd>k</kbd> from vim, Gmail and GitHub; <kbd>F2</kbd>, <kbd>⌥↵</kbd>, Shift Shift and "go to declaration" from JetBrains; <kbd>g</kbd> then a letter from GitHub and Gmail.

## Ground rules

- **A single key never fires while you type** in a field, a text box, a select or the node editor. <kbd>Esc</kbd> always works.
- **A key does exactly what its button does.** Where the button asks first (withdrawing a go-ahead, merge on green, restarting a node, accepting partial work), the key asks the same question. Nothing irreversible happens on one key press.
- **A key that does not apply says why** in a short message and changes nothing: <kbd>c</kbd> on a card that is not partial, <kbd>a</kbd> on a gate.
- **The keys are the page's own buttons.** They add no new API, and a person's controls stay a person's.
- **The browser's keys stay the browser's**: Stoat takes none of <kbd>⌘F</kbd>, <kbd>⌘O</kbd>, <kbd>⌘P</kbd>, <kbd>⌘B</kbd>, <kbd>⌘[</kbd> / <kbd>⌘]</kbd>, <kbd>⌘=</kbd> / <kbd>⌘−</kbd> or <kbd>⌘1</kbd>–<kbd>⌘9</kbd>.

On Windows and Linux, read <kbd>⌘</kbd> as <kbd>Ctrl</kbd>, <kbd>⌥</kbd> as <kbd>Alt</kbd> and <kbd>⇧</kbd> as <kbd>Shift</kbd>.

## The focus

The plan page has one focus: a card with a steady ring, or a row in the table. The moving keys move it, and the action keys act on it. With a card's detail open, the action keys act on that card, and the moving keys move the detail to the next card, like the next message in Gmail.

The focus is a card, not a position. When the plan refreshes and a card arrives ahead of yours, you stay where you were. The lens's ‹ › counter uses the same focus.

## Move

| Key | Does |
|---|---|
| <kbd>j</kbd> / <kbd>k</kbd> | Next / previous card in reading order: band by band, then column, then row. Under a lens, only the lit cards. In the table, the next row. |
| <kbd>←</kbd> <kbd>→</kbd> | The card one column upstream / downstream, in the same repository band |
| <kbd>↑</kbd> <kbd>↓</kbd> | The card above / below in its column, then on into the next band. In the table, the row above / below |
| <kbd>n</kbd> or <kbd>F2</kbd> | Next card that **needs you or is stuck** (✋, ⨯ or ⏸), whatever the lens. Wraps round, and says so when nothing does |
| <kbd>⇧N</kbd> or <kbd>⇧F2</kbd> | Previous one |
| <kbd>u</kbd> | Next card waiting on **a person**: a question, a go-ahead, a partial to accept, a merge (✋ only) |
| <kbd>b</kbd> | Jump to what this card is ultimately waiting on, its root blocker. Press again for the next blocker of the card you started from (JetBrains' *Go to Declaration*) |
| <kbd>⇧B</kbd> | List the cards that depend on this one (JetBrains' *Find Usages*) |
| <kbd>[</kbd> / <kbd>]</kbd> | Back / forward through the cards you have been on (JetBrains' Back and Forward) |

## Find

| Key | Does |
|---|---|
| <kbd>/</kbd>, <kbd>⌘K</kbd> or <kbd>⇧</kbd><kbd>⇧</kbd> (Shift twice) | Search the plan for a card |

The search matches as you type, on:

- the node **id**: `wv-hc-api-identity`, or fuzzily, `wvhc`;
- words from the **title**: `moves net11`;
- an **issue or PR number**: `5139`, `#5139`, `wolverine#5139` or `JasperFx/wolverine#5139`. A PR number finds the card whose PR it is.

<kbd>↑</kbd> <kbd>↓</kbd> pick a result. <kbd>↵</kbd> focuses the card and opens its detail, and <kbd>⇧↵</kbd> only focuses it. The search finds cards a lens mutes, and the result says which lens mutes it.

![Find a card](/screenshots/node-picker.jpg)
*Find a card, searching "marten": each result is a card's id and title, its issue or binding and its status, and the picker takes your typing as soon as it opens.*

To link to a card from a chat message or another session, use `/plans/{plan}/nodes/{id}`, which opens the card. `/plans/{plan}?focus={id}` focuses the card without opening it.

## Act on a card

These act on the focused card, or on the card whose detail is open.

| Key | Does |
|---|---|
| <kbd>↵</kbd> or <kbd>o</kbd> | Open the card's detail |
| <kbd>Space</kbd> | Peek: what the card is, why it is in its class, what it waits on, its claim and its question, in a panel that follows the focus. <kbd>Space</kbd> again or <kbd>Esc</kbd> closes it (JetBrains' Quick Documentation) |
| <kbd>⌥↵</kbd> | Every action on the card, each with its key. One that does not apply is greyed out with the reason. <kbd>↑</kbd> <kbd>↓</kbd> <kbd>↵</kbd> or the action's own key runs one (JetBrains' *Show Context Actions*) |
| <kbd>a</kbd> | Give the go-ahead. No confirm, like the button, and the message that follows has **Undo** |
| <kbd>⇧A</kbd> | Withdraw the go-ahead (asks first) |
| <kbd>e</kbd> | Expedite, or take it back |
| <kbd>m</kbd> | Switch between manual review and merge on green (turning it on asks first) |
| <kbd>c</kbd> | Accept partial work (asks first) |
| <kbd>r</kbd> | Restart the node through its runner (asks first) |
| <kbd>.</kbd> | Answer the agent's question |
| <kbd>p</kbd> | Open its pull request on GitHub: the open one, else the newest |
| <kbd>i</kbd> | Open its issue on GitHub |
| <kbd>y</kbd> / <kbd>⇧Y</kbd> | Copy the node id / a link that opens the node |

The <kbd>⌥↵</kbd> menu also has a few actions with no key: mark a person's node done, send accepted partial work back, edit the node, and add a note.

![The actions menu on a card](/screenshots/actions-menu.jpg)
*<kbd>⌥↵</kbd> on a card: every action with its key, and the ones that do not apply greyed out with the reason.*

## The page

| Key | Does |
|---|---|
| <kbd>1</kbd> <kbd>2</kbd> <kbd>3</kbd> <kbd>4</kbd> | Lens: All, ✋ You, ⨯ Stuck, ⟳ Moving |
| <kbd>t</kbd> | Switch between the board and the table |
| <kbd>z</kbd> | Fold or open the focused card's repository band |
| <kbd>⇧Z</kbd> | Fold every band, or open them all again. A band whose runner is calling out never folds |
| <kbd>Esc</kbd> | Close the peek, then clear the selection, then the trace, then the focus |

## The table

The **Table** view lists the same cards as the board, as rows, with the same cues: the class icon, status colour, what a person owes, the agent and its claim health, the PR line with its checks, a gate's steps, and the go-ahead. Rows come in three groups:

1. **Needs you or stuck**: a go-ahead, a merge, a partial, a question, a failed gate, a stalled claim or a hold.
2. **Being worked**: claimed, running, or with a PR open.
3. **Everything else**, in band order, repository by repository, upstream first.

Each group keeps the board's reading order. The lens filters the table the same way it mutes the board.

### Bulk go-aheads

Select rows with their boxes, or with these keys:

| Key | Does |
|---|---|
| <kbd>x</kbd> | Select the focused row, or take it out of the selection |
| <kbd>⇧X</kbd> | Select every row in view, or clear the selection |
| <kbd>a</kbd> | Give the go-ahead to every selected card that can take one |
| <kbd>⇧A</kbd> | Withdraw the go-ahead from every selected card that has one |

![The Table view with three rows selected](/screenshots/plan-table.jpg)
*Three rows selected: the bar offers approve and withdraw, says that 2 take no go-ahead and why, and has the quick selections awaiting a go-ahead and approved.*

The bar above the table has the same buttons, and two quick selections: every card **awaiting a go-ahead**, and every card **approved** and not done. A bulk go-ahead names every card it covers and asks first, exactly like a band's **approve all**, and it is one request recording one go-ahead per card. A selected card that cannot take a go-ahead (not an issue, done, a person's own node, or another plan's card) is left out, and the bar says how many.

## Anywhere

| Key | Does |
|---|---|
| <kbd>?</kbd> | Every shortcut |
| <kbd>g</kbd> then <kbd>b</kbd> | The ready board |
| <kbd>g</kbd> then <kbd>p</kbd> | Plans |
| <kbd>g</kbd> then <kbd>a</kbd> | Agents |
| <kbd>g</kbd> then <kbd>r</kbd> | Repositories |
| <kbd>g</kbd> then <kbd>m</kbd> | Memories |
| <kbd>g</kbd> then <kbd>e</kbd> | The Event Model |

The second key of a <kbd>g</kbd> sequence has a second and a half to arrive. After that it is a key of its own again.
