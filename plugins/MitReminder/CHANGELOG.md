# Changelog

## 1.3.0

**New**

- Added a bug icon beside the close button in `/mitreminder`. Click it after a missed reminder, even in combat, then paste the report with **Ctrl+V**. A tick confirms the copy. Nothing is sent automatically.
- Added details for the current and previous pull. The report shows your confirmed position, which actions could trigger a reminder, how the timeline synced and why a reminder was skipped. It distinguishes a queued reminder from a pop-up or hotbar highlight that was drawn.
- Added separate checks in the report for normal hotbars, cross hotbars and double cross hotbars. Try **Play preview** outside combat to check whether MitReminder finds the action on your visible bars.
- Added two local log files of up to 512 KiB each for older events. Reports and logs omit player names, chat, profile names, imported notes and raw ACT or IINACT messages.

## 1.2.0

**New**

- Added optional timeline sync through ACT's OverlayPlugin or IINACT. Start the local WebSocket server, then open **Group → Sync via ACT or IINACT** outside combat. Check the port (default `10501`) and select **Test**.
- Added connection status in **Group** during combat. **(WebSocket)** beside a mechanic means the timeline used that event to sync.
- Added the Utopian Sky light parties or spread, all four Fall of Faith hits and the second Burnished Glory to phase one of Futures Rewritten (Ultimate). The towers and the second Burn Mark now have separate rows.

**Changed**

- Changed ACT sync to use the local WebSocket server instead of reading log files. Your previous sync setting carries over. If the connection drops, MitReminder retries automatically and keeps tracking boss casts.
- Changed the timing of the second Powder Mark Trail to 02:10.6 in new FRU plans. Existing profiles keep their times. If you have an enemy reminder at 02:09.9, update it to match the new hit time.
- Changed the editor to explain which actions you can preview but cannot use for combat reminders. For actions that replace another button, such as Accession, use **Pop-up** to preview them.

**Bugs Fixed**

- Fixed a bug that could cause the FRU timeline to lose sync between the two Burnished Glory casts.
- Fixed a bug that could make **Play preview** miss dimmed actions on visible hotbars, including double cross hotbars, outside combat.

## 1.1.0

**New**

- Added search to the Action dropdown in assignments and Review. Type a name or initials such as `HoC` for Heart of Corundum. Use the arrow keys to browse, Enter to choose and Esc to cancel.
- Added a **My job** filter that shows your job and role actions at your current level or the duty cap, whichever is lower. Choose a party position or **All jobs** to plan for someone else. The list returns to your job when you reopen it or switch jobs.
- Added action icons to the search field, results, timing line and reminder pop-up.
- Added Helios Conjunction to the Astrologian planner from level 96.

**Changed**

- Changed the pop-up to keep the action name and icon in place during the countdown and highlight **Press now** when it reaches zero.
- Changed Review to show the question first and highlight missing targets.

**Bugs Fixed**

- Fixed a bug that could hide the R2 column in a narrow window.
- Fixed a bug that could suggest an action for the wrong job when adding an assignment.
- Fixed a bug that could misread a pasted sheet with blank columns, padded phase headings or punctuation inside quoted notes.
- Fixed a bug that could flag shields on different players as conflicting.
- Fixed a bug that could miss cooldown conflicts across different mechanic orders in M9S and M11S.
- Fixed a bug that could leave reminders paused after a death before the pull or a missed phase change.
- Fixed a bug that could interrupt timeline sync when many enemies cast at once or when Holiest of Holy and Faith Unmoving overlap in DSR.

## 1.0.0

**New**

- Added `/mitreminder` to plan group mitigation for M9S through M12S and all seven supported Ultimates. Create, copy, rename or delete profiles for each group.
- Added imports from copied tables, notes, Pastebin and shared profiles. Preview a plan before saving it. Review uncertain assignments separately from fight instructions.
- Added a guide and tested examples for turning raid sheets into profiles with an AI assistant, including an eight-player LPDU TOP example with manual LB3 calls.
- Added personal reminders for your confirmed position. Choose a hotbar frame, a countdown on the button or a pop-up. MitReminder never presses actions or changes targets.
- Added boss-cast tracking and optional sync from local ACT logs. ACT sync starts off. Reminders pause when the timeline is uncertain.

**Bugs Fixed**

- Fixed a bug that could show an opening reminder after a long freeze across the start of combat.
- Fixed a bug that could let a hidden hotbar action block the next visible reminder.
- Fixed a bug that could drop a countdown when you started casting.
- Fixed a bug that could activate an optional or skipped assignment from a pasted table.
