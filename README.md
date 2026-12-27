# alizea1337's Dalamud Plugins

A custom Dalamud repository for my plugins. Each plugin lives under `plugins/<Name>/` and is
built and published separately by GitHub Actions.

## Install

Dalamud Settings → Experimental → Custom Plugin Repositories → add:

```
https://raw.githubusercontent.com/alizea1337/DalamudPlugins/main/repo.json
```

## Plugins

| Plugin | Description | Status |
|---|---|---|
| [Gambit](plugins/Gambit) | Triple Triad match advice, optional autoplay, deck advice, an NPC tour and statistics. | stable |
| [Keystroke](plugins/Keystroke) | Automates Keybound Brawler typing with humanized input, auto-queue and reward tracking. | stable |
| [Provenance](plugins/Provenance) | Turns a Teamcraft list into finished items: gathers, buys and crafts every material for you. | stable |
| [Tenpai](plugins/Tenpai) | Doman Mahjong tile advice, optional autoplay and statistics. | stable |

## Mitigation planning

[MitReminder](plugins/MitReminder/README.md) is a standalone development plugin for editing and sharing
mitigation plans. See the [AI import guide](plugins/MitReminder/AI-IMPORT.md) for templates from raid sheets.
In-game verification is pending and the plugin is outside the release feed.

## Releasing

Push a tag named `<Plugin>-v<version>` (for example `Keystroke-v0.1.0`). The workflow builds the
plugin with the Dalamud SDK, attaches `latest.zip` to a GitHub release, and rewrites `repo.json`
on `main`. Tags containing `-testing` (e.g. `Keystroke-v0.1.0-testing`) publish to the testing
track only.

## License

MIT unless a plugin folder says otherwise.
