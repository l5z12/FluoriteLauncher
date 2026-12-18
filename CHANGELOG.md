## 0.1.1 (2026-12-18)

### Features

- initial commit
- hide instances from the Library
- new, hide, remove and select Library groups
- make Show on Discord opt-in
- let users choose how long Fluorite keeps its logs
- start a new instance from Home's latest-version cards
- let users choose what clicking a version card does
- add the fluorite.l5z12.dev website
- show the name and tagline in the website's link previews
- keep SVG masters of the link previews
- drop a modpack file anywhere in the window
- find a modpack file's icon by its hash
- redesign the Install modpack dialog
- pick a group when installing a modpack
- dismiss mod issues
- list dismissed mod issues
- add version selection to Browse install buttons (#22)
- fix mod problems automatically
- turn fixing mod problems on in Settings
- refresh Home with F5
- delete for good with Shift+Del
- choose what to type before an instance is deleted for good
- export from the right-click menu, with a new export dialog (#28)
- copy the link of news and patch notes on Home (#30)
- sign an account in again, in place (#31)
- play several sessions of one instance at once (#32)
- an overview of the instance, its first tab (#34)
- choose the colour of instances' letter tiles (#35)
- expand the Settings About section (#42)
- swap copy icons to a checkmark instead of showing a flyout (#44)
- remember sessions across restarts (#45)
- add Ctrl+F log search (#46)
- add dedicated page for worlds (#47)
- configure shortcut storage location and icon style (#48)
- add Android-style developer options (#58)
- add .flconfig config templates with diff confirmation (#65)

### Fixes

- address review of Library hide and groups
- make the privacy policy match what Fluorite does
- prune old logs at startup and keep the days box whole
- open one new-instance dialog at a time, never with a stand-in version
- deploy the website in push order; Windows 10 2004 counts as supported
- say Windows 10 2004+ on the link previews; check fonts before writing
- don't crash when Fluorite is opened with a modpack file
- install a modpack dropped on an instance's worlds or content
- only take a drag that holds a modpack file
- time-limit the modpack lookup by hash
- keep dismissals while either side of the problem is away
- show Chinese pack names that another launcher garbled
- read Chinese names in zips without the UTF-8 flag
- read each zip's names in one encoding, never with "?"
- drop § codes from the file name shown for packs without a description
- don't turn mods off when a hiccup or a stale problem list is to blame
- keep Home's F5 from crashing, doubling up or stalling
- keep Home and the version manifest working through bad data
- don't fill the back button grey when it's disabled
- fall through bad mirrors, and keep bad answers out of the offline copies
- never lose what Undo asked back, and finish deletes that fail partway
- write files whole, so a failed write never leaves a broken one (#29)
- no build warnings from the session page's instance button (#33)
- add launchSettings.json for MSIX debugging in Visual Studio (#41)
- improve Simplified Chinese translations (#55)
- clear packaged language override when switching back to system (#59)
- re-enable card play button when all sessions close (#64)
