# Proposal: Bring PluginManager into the official QuickLook distribution

> Draft proposal only — no code changes in this PR. If the idea is not a fit, please feel free to close it.

## Background

`QuickLook.Plugin.PluginManager` is a community plugin I maintain. It gives QuickLook a plugin version manager:

- Lists installed plugins with versions and update status
- Installs / updates plugins from the official [Available Plugins](https://github.com/QL-Win/QuickLook/wiki/Available-Plugins) wiki catalog
- Batch update with a **single restart** (v1.2.0)
- Views plugin configs / logs and runs repair actions

It has been listed in the official plugin wiki since 2026-10-29 (entry updated to v1.2.0) and is publicly released at [v1.2.0](https://github.com/yancongya/QuickLook.Plugin.PluginManager/releases/tag/v1.2.0).

## The gap

The wiki already serves as a plugin catalog, but users have no built-in way to see installed plugin versions or update them. This plugin fills that gap without changing the main program.

## What I am asking

Would the maintainers consider any of the following, and which would you prefer?

1. **Ship the `.qlplugin` as an official Release asset** — no main-program code changes; users download and double-click to install. Lowest effort, no architectural impact.
2. **Transfer the repository to the `QL-Win` organization** — the plugin becomes officially maintained; history / stars / issues are preserved. I am happy to hand it over.
3. **Bundle it as a built-in plugin** — bundled with the installer. Highest effort: full translations for all supported languages, CodeMaid style, and a non-standard entry point. I can do the work if there is appetite, but I understand this may conflict with the minimal-core philosophy (see #1916).

## Relation to #1916

This is a working, released implementation of the plugin-management part of #1916. I am opening a proposal first instead of a large code PR so we can agree on whether it is wanted at all.

## What happens next

If there is interest, please tell me which direction you prefer and I will prepare a proper implementation PR. If not, feel free to close this — no hard feelings.

Thanks for considering.
