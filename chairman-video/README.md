# Customer Experience Portal — Chairman update video

About 2 minutes. Filmed from the real React app (`../React-Frontend/`) in its sample-data mode, with these demo roles: Admin, Customer Experience manager, Internal Audit and Marketing Lead, Dubai environment CEO and HR director. No AI video generators were used.

Pipeline: Playwright + headless Chrome (capture and frames) · edge-tts `en-US-AndrewNeural` at **+12%** (voice, with word timings) · numpy (synthesized music bed) · ffmpeg (mix to -16 LUFS, encode).

## Rebuild

| Step | Command | When to re-run |
|---|---|---|
| 1. Capture screens | `node 1-capture.mjs` | The app changed. It starts Vite on :5181 with `VITE_API_URL` empty (sample data) if it isn't running |
| 2. Generate voice | `python 2-voice.py` | Narration in `script.json` changed (only changed scenes are re-voiced) |
| 3. Timeline + audio | `python 3-build.py` | After 1 or 2, or after changing beats |
| 4. Render | `node 4-render.mjs --sheet`, then `node 4-render.mjs` | Always last |

## What is applied only to the video (the app is untouched)

- **New logo.** `assets/` holds transparent crops from `CX5 logo (1).pdf`: green (Customer Experience team, the default), orange (environment CEOs and Sales), blue (Chairman / Admin), purple (HR), plus a dark-ink green version for the app's white sidebar. The capture swaps the app's logo for it.
- **Demo names.** `lib/demo-seed.mjs` rewrites the realistic surnames, first-name-only staff, abbreviated shopper names, emails and phone numbers in the sample data at capture time.
- **Pronunciation.** `script.json` → `phonetic`: C R M, C E O, H R, P S I. The narration says "Customer Experience" in full.

Output: `out/customer-experience-portal-chairman-update.mp4`, 1920×1080, 30 fps, H.264 yuv420p bt709, AAC 192k, +faststart.
