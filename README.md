# OlympusPlusPlugin

The server side of [OlympusPlus](https://github.com/Jacob-Lucado/OlympusPlus) for PlusEMU. OlympusPlus is the Olympus interface ported to PlusEMU; this plugin adds what that interface needs from the emulator and PlusEMU does not have on its own.

It needs a PlusEMU build with plugin packets (`[PacketId]`, the 12000-12999 range), `IRoomEntryListener`, `IRoomChatListener` and `IProgressListener` with the `accept_friend` and `purchase_photo` actions, and `IWebEndpoints`.

## Features

- Room surface style: floor and wall opacity and tint, and the color behind the room.
- Room ambient: color grading for a room, fixed or as a day cycle.
- Builders Tool furni style: opacity, size, offset and tint, for one furni or the whole room.
- Hotel view landing page: artwork, the viewer's avatar, five promo boxes, community goals with votes and rewards, and the Hall of Fame.
- Rare values: the shop price of every furni sold alone for diamonds.
- Badge leaderboard: total badges, achievement score and one board per badge rarity.
- Friends' rooms: where your friends are right now, for the friends dock.
- Emulator stats panel for staff.
- Mentions: `@name`, `@room`, `@friends` and `@everyone` in room chat, stored and shown live.
- Fortune wheel: daily free spins, bought spins, weighted prizes and the in-client prize editor.
- Identity: nick icons, prefixes from the hotel's list or made by the player, the order they show in, and infostand decoration. The whole room sees every change at once.
- Custom badges: players draw 40x40 badges in the badge creator, edit and delete them. The image goes into the badge folder the client loads badges from, and every client learns the badge's name.
- Hotel view images: staff who edit the hotel view upload artwork into the client's images/reception folder.
- Gram: the phone's photo feed. Players post camera photos they own or short texts, and photos published from the camera are posted too. They like, comment and follow; feeds show the whole hotel, home (friends and followed players), popular posts or one player. New posts appear live.
- Chat GIFs and voice messages: GIFs come from Klipy (set `klipy.app.key` in the client's ui-config). Voice messages up to 30 seconds are saved on the emulator and served at `/usercontent/voice/`, then removed after 7 days.
- Soundboard: the room owner turns it on and everyone in the room hears the sounds players play, with a short cooldown per player. The first start adds 15 sounds that ship with the client. Staff edit the list in Housekeeping.
- Room YouTube player: the room owner turns it on in the room settings and plays a YouTube video, with a playlist, for everyone in the room. Players who walk in later catch up, and the player shows who is watching.
- Translation: players translate chat through the Google Cloud Translation API. Set `olympus.translation.google.key` to turn it on.
- Discord: the Discord window shows the link the website keeps in `website_discord_accounts`. Players link on the website and can unlink in the hotel.
- Friend messages: players delete their own messages for both sides. The moderation log keeps them.
- Builders Club: the furni count for the Builders Club window.
- Housekeeping: find players and rooms, ban, unban, mute, kick, disconnect, change a role, trade lock, reset a password, give currencies, furni or HC, send a hotel alert, open, close, mute, empty, transfer or delete a room, and read the dashboard and the action log. Every action goes through PlusEMU's own services, and staff cannot act on someone who outranks them. A reset password is hashed the way the website checks it and signs the player out.
- Badge admin: every badge with its owner count, a rarity staff pin for the badge leaderboard, and badge uploads into the hotel's badge folder.
- Catalog editor: pages and offers saved straight into PlusEMU's catalog tables. Every change goes live at once, reloads the catalog for everyone and is written to `catalog_admin_log`. PlusEMU has no drafts, so undo and SQL import or export are off.
- Furni editor: edits the `furniture` table and the furni text clients download. The first text edit keeps the original, so staff can put it back. Furni that players own or the catalog sells cannot be deleted.
- Battle Pass: seasons with a free and a premium reward track. Players earn XP from tasks, from each day they log in and from time online. Rewards are credits, duckets, any other currency, badges or furni, and the premium track needs Habbo Club. Staff edit seasons, rewards and tasks in the client. The first start adds an example season.
- Builders Tool avatar height: builders set the height avatars walk at on one tile or the whole room. Each tile is a hidden walk magic tile.
- Credits check: at login the client proves the Olympus UI credits are unchanged. A client that answers wrong is disconnected.
- Guest visits: players the website made with **Enter as a guest** get a countdown in the hotel and are held back from what only members can do, such as making rooms, trading, the catalog and friends. Each held-back action, and good moments like an earned badge, shows a card asking them to save their progress with a free account. Warnings come when 60, 30, 15, 5 and 1 minutes are left, and the guest is sent out when the visit ends. The website keeps the visits in `website_guest_accounts` and deletes the player afterwards.

More features follow.

## Build

```
dotnet build src -c Release -p:PlusEmuDir=/path/to/EMU
```

`PlusEmuDir` defaults to `../EMU` next to this folder.

## Install

Copy `src/bin/Release/plugin/OlympusPlus` into the emulator's `plugins` folder, so it holds `plugins/OlympusPlus/OlympusPlus.dll`, then restart the emulator. The plugin creates its tables on start.

## Settings

| Key in `server_settings` | Default | Use |
| --- | --- | --- |
| `olympus.hotel.timezone` | `America/New_York` | The time zone day cycles run on. |
| `olympus.badge_leaderboard.cache_seconds` | `300` | How long the badge leaderboard is kept before it is built again. |
| `olympus.badge_leaderboard.entries_per_board` | `100` | Players shown on each board. |
| `wheel.free_spins_per_day` | `1` | Free spins everyone gets each day. |
| `wheel.spin_cost`, `wheel.spin_cost_type` | `50`, `5` | Price of an extra spin; the type is -1 credits, 0 duckets, 5 diamonds. |
| `mentions.enabled` | `1` | `0` turns mentions off. |
| `mentions.cooldown.ms` | `3000` | Wait between two mentions by one player. |
| `mentions.room.cooldown.ms` | `15000` | Wait between two `@room`, `@friends` or `@everyone` mentions. |
| `mentions.max.targets` | `50` | The most people one message can mention. |
| `mentions.store.limit` | `50` | Mentions shown in the list. |
| `mentions.room.aliases`, `mentions.friends.aliases`, `mentions.everyone.aliases` | `room`, `friends`, `all,everyone` | Words that mention a group. |
| `olympus.prefix.max.length` | `15` | The most characters a custom prefix can have. |
| `olympus.prefix.max.owned` | `60` | The most prefixes one player can own. |
| `olympus.prefix.price.credits`, `olympus.prefix.price.points`, `olympus.prefix.price.points.type` | `0`, `500`, `0` | Price of a custom prefix. |
| `olympus.prefix.font.price.credits`, `olympus.prefix.font.price.points`, `olympus.prefix.font.price.points.type` | `0`, `250`, `0` | Added to the price when the player picks a font. |
| `olympus.prefix.blacklist` | `admin;staff;moderator;...` | Words a custom prefix can't contain, split by `;`. The word filter applies too. |
| `olympus.usercontent.directory` | `usercontent` | Folder for uploaded files: voice messages, Gram photos, custom badges and hotel view images. |
| `olympus.usercontent.url` | `http://127.0.0.1:8080/usercontent/` | Public address of that folder. Use your web server's public address behind a proxy, and set the client's `chat.attachments.voice.url` to the `voice/` folder under it. |
| `olympus.gram.photo_url` | (empty) | Address in front of `/camera/<id>.png` for Gram photos. Empty uses the client's own site. |
| `olympus.custombadges.directory` | (empty) | The folder `badge.asset.url` points to (the album1584 folder), on the machine that serves it. Custom badges stay off until it is set. |
| `olympus.custombadges.max` | `5` | Custom badges per player. |
| `olympus.custombadges.price` | `0` | Price of a new custom badge. |
| `olympus.custombadges.currency` | `-1` | -1 for credits, or a currency type. |
| `olympus.custombadges.max_bytes` | `20000` | Largest badge image. |
| `olympus.reception.directory` | (empty) | The client's `images/reception` folder, on the machine that serves it. Uploads stay off until it is set. |
| `olympus.soundboard.cooldown_seconds` | `5` | Seconds a player waits between soundboard sounds. |
| `olympus.translation.google.key` | (empty) | Google Cloud Translation API key. Translation stays off until it is set. |
| `olympus.translation.google.url` | `https://translation.googleapis.com/language/translate/v2` | The translation API address. |
| `battlepass.xp_per_login` | `50` | XP for each day a player logs in during the season. |
| `battlepass.xp_per_hour` | `30` | XP for each hour online during the season. |
| `olympus.badge_leaderboard.rarity.<tier>_max_owners` | rare 50, epic 10, legendary 3, mythical 2 | The most owners a badge can have and still count as that rarity. |

## Permissions

PlusEMU only knows its own permission keys, so each staff tool uses the closest one:

| Tool | Key |
| --- | --- |
| Edit the hotel view landing page | `command.update_promotions` |
| See the emulator stats panel | `command.stats` |
| Mention everyone online with `@everyone` | `command.alert` |
| Mention every online friend with `@friends` | `command.roomalert` |
| Edit the fortune wheel prizes | `fortune_wheel.manage` |
| Edit Battle Pass seasons, rewards and tasks | `rewardtrack.manage` |
| Edit the soundboard's sounds | `command.update_configuration` |
| Open housekeeping, find players and rooms, read the dashboard and log | `moderation.tool` |
| Ban and unban | `moderation.ban` |
| Mute | `moderation.mute` |
| Kick from a room | `moderation.kick_any` |
| Disconnect | `moderation.disconnect_any` |
| Trade lock | `moderation.trade_lock_any` |
| Change a role, reset a password | `housekeeping.roles.manage` |
| Give credits, duckets or diamonds | `command.give_coins`, `command.give_pixels`, `command.give_diamonds` |
| Give furni or HC | `command.give` |
| Hotel alert | `command.ha` |
| Open, close or transfer a room | `room.owner.any` |
| Mute or empty a room | `command.roommute`, `command.roomkick` |
| Delete a room | `room.delete_any` |
| Badge admin | `command.update_badge_definitions` |
| Catalog editor | `command.update_catalog` |
| Furni editor | `command.update_furni` |

While no role has `fortune_wheel.manage`, `rewardtrack.manage` or `command.update_badge_definitions`, the plugin gives them on start to every role that has `housekeeping.roles.manage`.

## Packets

`protocol/olympus-packets.json` lists every packet id. The client keeps the same table. After a change, copy the table here and run `python3 protocol/generate.py`.

## License

GPL-3.0, like PlusEMU and Olympus.
