---
name: zenith-ui-review
description: Review Zenith Launcher AXAML, theme, accessibility and motion changes. Use for UI reviews and final visual checks.
---

# Review changed interactions

1. Identify the affected screen, task and previous behavior. Compare the same state before and after at the smallest supported window size and at normal and high DPI.
2. Inspect changed AXAML for static brushes, literal colors, missing binding types, unstable image sizes, inherited layout rounding and duplicate popup borders. Distinguish named selectors from colors.
3. Switch dark, light and custom accents live. Measure actual foreground/background contrast including hover and focus. Target 4.5:1 for normal text and 3:1 for large text and essential indicators.
4. Try long German, Ukrainian and Russian labels, a long path and changing counts. Preserve access to truncated values. Check keyboard traversal, visible focus, Enter/Space, Escape and focus return.
5. Exercise loading, empty, failure, retry and populated states where applicable. Check virtualization, scroll stability and stale responses. Interrupt transitions and disable motion.
6. Follow the visible intent through controls, binding, command, service request and actual result. Check a selected nondefault version or target against a different latest/default value, changing selection mid-flight, disabled controls and cancellation. Verify the state shown after completion matches the operation that actually occurred.
7. Report issues in severity order with file, line, reproduction and suggested fix. Separate static evidence, headless tests and observed desktop results. Explicitly mark untested states.
