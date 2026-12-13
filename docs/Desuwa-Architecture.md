# Desuwa · Architecture Notes

*Desuwa should be a highly configurable desktop.*

## Part 1 · How should we organize a scene?

### A noun and a few adjectives

My first sketch starts with a tree of nodes. The tree is the source of truth for the structure of a scene, an object, or a prefab. Each node represents an object. The root of the scene is itself a node.

Inside each node, I want exactly one **Content Behavior** and any number of **Modifier Behaviors**. The content tells me what the object is. The modifiers describe how it behaves, where it appears, and how it looks.

I think of them as a noun and a few adjectives. When I say “a translucent, draggable clock,” I can point to the clock long before I know how the renderer will draw it.

```mermaid
flowchart TD
    Root["Scene root"] --> A["Node A"]
    Root --> B["Node B"]
    A --> AC["Content · Clock"]
    A -.-> AM["Modifier · Draggable"]
    A -.-> AO["Modifier · Opacity"]
    B --> BC["Content · Container"]
    B -.-> BM["Modifier · Anchored position"]
```

*Figure 1. Each node owns one content behavior. The dashed lines show optional modifiers.*

In this first model, the node manages all its behaviors. The interfaces and base classes a behavior inherits determine its category and the slots it can occupy. That gives us a way to check the type of each attachment.

### What happens when a behavior needs another behavior?

Take a `ContainerBehavior`. It fits the content slot just fine. But how does it arrange its children? Suppose it needs an `ArrangementBehavior` and can optionally use a sorting behavior.

```mermaid
flowchart TD
    N["Node"] -->|Required content| C["ContainerBehavior"]
    C -->|Required arrangement| A["StackArrangementBehavior"]
    C -.->|Optional sorting| S["Sort by size"]
    N -.->|Optional positioning| P["AnchoredPositionBehavior"]
```

Now the container has to ask its node, “I need an arrangement to work. Do you have one?”

In this sketch, a node joins the rendered scene once all its internal dependencies are satisfied. I called it an **assembled node**. Until then, it remains **unassembled**.

I’m already a little suspicious of this design. If I know every container needs an arrangement, why am I making the container go looking for one?

> Could the container own that slot?

### What if the noun itself could be the node?

Let’s remove the separate `Node` object and let the content take its place in the tree. I’ll call that object an **Element**.

```mermaid
flowchart TD
    C["Container element"] -->|Owns| A["Active arrangement"]
    C -->|Child| E["Clock element"]
    E --> F["Time zone and format"]
    E -.-> T["Transform modifier"]
    E -.-> P["Position modifier?"]
```

An element can expose the capabilities that determine which modifiers it accepts. Anything it needs in order to work, it can own directly. A container can start with a grid and let me swap in a different arrangement later.

I lose some freedom to assemble arbitrary combinations at runtime. I think that’s a good trade.

There’s one more thing I’d move out of the box, though. Look at that `PositionModifier` again. **Whose position is it?**

### Does a clock know which cell it lives in?

Say I switch a panel from a grid to a free layout, move my clock, then switch back. I want the same clock, the same time zone and, please, my old cell back.

| What I do | Where I see the clock | What the panel remembers |
|---|---|---|
| Place it in Grid | Row 1, column 2 | Grid has a cell for this clock. |
| Switch to Free and drag it | `(111, 23)` | Free has a point. Grid still has its cell. |
| Switch back to Grid | Row 1, column 2 | Both placements survive. |

I’d let the container remember a placement for each child in each layout. The clock keeps its ID. Grid remembers a cell. Free remembers a point.

On first use, pick a vacant cell. If the old one is taken when I return, try the next free one.

### What does each object own?

| Owner | Responsibility |
|---|---|
| Clock | Its time zone and format. It can also expose a text capability. |
| Container | One active `Arrangement`, with a default such as Grid. |
| Parent–child relationship | A placement per layout, keyed by the child’s stable ID within that parent. |
| Modifier | Its own settings. A shadow can travel with the clock. |

If I drag the clock to a different parent, the new parent chooses its placement. One undo restores the previous parent, order, and placement together.

### So what can I attach?

A neon text effect needs access to text. Let it ask for `TextRenderable`. A clock and a label can both implement that interface without knowing the effect exists.

Check the types when constructing the scene in code. Check the same contract when loading a document.

That still leaves an awkward question. What if two perfectly legal modifiers both want to move my clock?

## Part 2 · Who gets to move the clock?

I grab the clock while it floats up and down. It snaps to a 16 px grid. Where should it land if I let go halfway through the animation?

### Follow one coordinate through a single frame

```mermaid
flowchart TD
    D["Drag proposes y = 109"] --> S["Snap to 112"]
    S -->|On release| P["Save y = 112 in Free"]
    S -->|For this frame| A["Floating animation adds 3"]
    A --> R["Draw at y = 115"]
```

**I see 115. On release, I save 112, once.**

Escape discards the preview. Undo after a drop restores the previous point. While I drag, `FollowMouse` pauses. On release it resumes from the new position, using a fresh pointer offset so the clock doesn’t jump.

### How many modifiers can run, and in what order?

Three different questions hide in that one sentence.

| Question | Example | Rule |
|---|---|---|
| Who has control? | Dragging and `FollowMouse` | Only one controller can drive a drag at a time. |
| Can I add another one? | Two shadows on one clock | Let both coexist. Give each instance its own ID. |
| Does the order matter? | A shadow and a crop | Preserve the order of the operations. |

Try cropping to the clock’s original bounds. The same two operations give us two different results.

| First operation | Second operation | Result |
|---|---|---|
| Draw the shadow | Crop the result | The crop cuts off the part of the shadow outside the clock. |
| Crop the clock | Draw the shadow | The shadow can extend beyond the cropped edge. |

### What happens if I hit Save right now?

My panel fades from 20% to 80% opacity on hover. I hit Save when the panel is at 53%.

| Where the value lives | What it says |
|---|---|
| Document | Resting opacity 20%, hover opacity 80%, duration 200 ms. |
| Runtime | The pointer is inside. The transition is 55% complete. |
| This frame | For a linear fade, `20% + (80% − 20%) × 0.55 = 53%`. |

Save the settings. When I reopen the scene with the pointer outside the panel, I should see **20%**.

If I edit the resting opacity during the fade, the inspector should show both the value I’m editing and a read-only preview of the current result.

> **A quick test**  
> Drag for a hundred frames, drop, then undo once. The clock should return to its starting point. My animation can keep running the whole time.

Now, what if my next child comes from a folder?

## Part 3 · The file I never put in the tree

I put one clock in a panel and point the panel at my Desktop folder. A moment later I download `notes.pdf`. Who added the second child?

```mermaid
flowchart TD
    subgraph Saved["What I saved"]
        C["Clock #7"]
        B["Desktop folder binding"]
    end
    B -->|Read directory| F["Current files"]
    C --> V["Visible children"]
    F --> V
    subgraph Screen["What I see"]
        VC["Clock #7"]
        VF["notes.pdf"]
    end
    V --> VC
    V --> VF
```

The document owns the clock and the folder binding. The directory tells me which files exist. I combine the two lists to build the panel’s visible children.

### How does a file remember its place?

Give each folder binding an ID. Within that binding, ask the source for a stable item key. Together, `(bindingId, itemKey)` identifies one appearance of a file in this panel.

When I move the icon, save only its placement override under that pair. A second panel can show the same file in a completely different spot.

If the key survives a rename, the placement follows. A path alone can’t tell a rename from a replacement. If the identity is uncertain, start fresh.

If the folder goes offline, keep the overrides and show a retry action.

### So what exactly did I drag?

Dropping a file into Favorites adds a reference. Dropping it into a real folder might move it on disk. Let the target propose an action and show **Add shortcut** or **Move file** under the pointer before I release it.

**Undoing a layout edit must never move a file on disk.**

### One little prototype to try

- [ ] Put the clock and a live folder in one panel. Add a PDF outside Desuwa and watch it appear.
- [ ] Switch from Grid to Free and back. Both items should recover their cells.
- [ ] Cancel one drag. Finish a second, then undo. Check the original position.
- [ ] Save mid-fade. Reopen with the pointer outside the panel. Expect 20% opacity.
- [ ] Take the folder offline. The clock should still tick. Reconnect and retry.

If all five work, I’d keep the Element model. The clock still has no idea what a grid is. I rather like that.

