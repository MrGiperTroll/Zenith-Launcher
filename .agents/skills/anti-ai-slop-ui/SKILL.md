---
name: anti-ai-slop-ui
description: Design or refine Zenith desktop screens, dialogs, cards and flyouts. Use for hierarchy, density, copy and interaction decisions before AXAML implementation.
---

# Design around the player's task

1. Identify who uses the screen, the decision they need to make, the primary action and what must remain visible. For an existing screen, inspect a sibling and identify a concrete problem before changing its appearance.
2. Plan the reading order with realistic game versions, filenames, counts and translated labels. For a new layout compare two arrangements against the same small window and longest strings. Choose the one with clearer actions and fewer navigation steps.
3. Reuse the shell's type hierarchy, spacing, density, control classes and live tokens in PROJECT.md. Use grouping and whitespace before adding containers. Keep frequent actions reachable and destructive actions distinct. Label actions with precise verbs.
4. Design loading, empty, offline, error, retry and success states together. Keep controls stable while data arrives. Show which instance or version an action affects. Preserve keyboard access to hover actions.
5. Keep flat desktop surfaces. Avoid decorative gradients, glass, glow, shadow stacks, giant radii, repeated pills, ornamental icons and idle motion. Use PopupBoxShadow only for popup surfaces. Do not import web fonts, palettes, components or dependencies.
6. Implement via avalonia-dev. For motion consult zenith-motion. Compare the result against the original task using zenith-ui-review, including the actual running view when available. Describe remaining issues without claiming unseen results.
