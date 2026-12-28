# Discord wake alarm

Wakes you up on Windows when someone on your list joins a Discord voice channel or pings you
(@you, @everyone, a role, a reply). The PC plays a loud siren and your phone rings.

Every join rings, even a 1 second visit. After a ring, the same person joining again within a
minute does not ring twice.

## Start

1. Download the zip: green **Code** button > **Download ZIP**.
2. Before unzipping, right-click the zip > Properties > tick **Unblock** > OK. No such box? Carry on.
3. Right-click the zip > **Extract All**.
4. Open **SETTINGS.txt** and check who and where it watches. See [below](#use-your-own-server-and-people).
5. Open **START ALARM**. If Windows warns you, press "More info", then "Run anyway".
6. A setup page opens in Firefox. Do its 5 steps, once.

After that, open **START ALARM** before you sleep.

You need Windows 10 or 11 and Firefox. Your normal browser can stay as it is.

## Use your own server and people

`SETTINGS.txt` comes with the IDs this was first made for. If those are the ones you want, leave it
alone. Otherwise swap them for yours. You can add as many channels and people as you like, with
commas between them:

```
server = 1401859753042247690
voice channels = 1585364716635562216
text channels = 1586485509952241839
people = 155427034355466240, 159113184756760577
```

To get an ID, open Discord's User Settings > Advanced and turn on **Developer Mode**. Then
right-click a server, channel or person and choose **Copy ID**.

After a change, open START ALARM again, press **Setup steps** and do step 2 again.

## Every night

- The alarm window is green and says "Alarm is on".
- You pressed **Test everything** and heard the PC and the phone.
- Headphones are unplugged and speakers are on.
- The PC is plugged in, and a laptop's lid is open.
- Windows Update is paused.

## Good to know

- **STOP**, Enter or Space stops the siren. It stops by itself after 10 minutes, and your volume
  goes back to what it was.
- If Firefox crashes, Discord logs out or the internet drops for 90 seconds, the PC rings and
  tells you why.
- It can't ring if the PC is off, asleep or restarting. Your phone only rings while the PC and
  Firefox are running.
- Stay in calls with your normal Discord app. Firefox only watches.
- Keep the alarm window open. If it is closed, the Discord tab makes the noise instead, but only
  at your current volume, and nothing warns you if Firefox stops.
- An iPhone makes one short sound and can't keep ringing, so count on the PC.
- Phone alerts pass through [ntfy.sh](https://ntfy.sh), a public relay. They contain the person's
  name and a link, never the message. Your alert name works like a password, so keep it private.
- It reads Discord in your browser and sends nothing to Discord. Discord's rules still don't allow
  scripts like this, so there is a small risk to your account.

## If Windows blocks it

"Smart App Control blocked..." has no "Run anyway" button. The PC siren can't run while that
setting is on.

## How it works

| Part | What it does |
|---|---|
| `files/discord-alarm.user.js` | Runs in Firefox with Violentmonkey. Watches Discord, tells the alarm window and sends the phone alert. |
| `files/alarm.cs` | Plays the siren on every sound output, puts the volumes back, and rings if Firefox stops reporting. Only programs on your PC can reach it. |
| `files/alarm.ps1` | The window. |
| `files/setup.html` | The setup page. |
| `test/windows.ps1` | Runs on a GitHub Windows PC after every change: presses the buttons and measures the sound. |

There is nothing to install or compile: it uses the PowerShell and C# compiler that come with Windows.

## Remove it

Close the alarm, delete the folder, remove Violentmonkey from Firefox and delete
`%LOCALAPPDATA%\DiscordAlarm`.
