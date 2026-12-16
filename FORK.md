# About this fork

This is `yarinsa/rvt-mcp`, a fork of [bimwright/rvt-mcp](https://github.com/bimwright/rvt-mcp) under the Apache License 2.0 (see `LICENSE` and `NOTICE`).
It is not an official bimwright release.

The `elad` branch is upstream `master` plus these tools:

| Tool | What it does | Upstream discussion |
|---|---|---|
| `revit_preview_changes` | Runs `move_elements` commands, exports one view before and after, rolls everything back and returns both images with a diff. | bimwright/rvt-mcp#138 |
| `revit_create_review_view` | Creates or updates a 3D view with a section box and camera around given elements, and fades everything else. Changes no model element. | bimwright/rvt-mcp#145 |

Every change is listed under the first section of `CHANGELOG.md`. Upstream is merged into this branch from time to time; the maintainer is welcome to take any of these changes.
