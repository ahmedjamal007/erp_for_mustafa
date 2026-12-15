# Feature explainer videos (POS module)

Client requirement R3. **A POS feature is not complete until its explainer video is rendered and checked.**

## Rules

- Remotion lives only in `videos/` at the repository root. Never add it to the application.
- Create the project with `npx create-video@latest` (blank TypeScript template) when the first POS feature is done.
- Show only behaviour that was **actually built**. When a feature changes, update and re-render its video in the same task.
- Use real screenshots/recordings of the app (`public/<feature-id>/`, `staticFile()`, `<OffthreadVideo>`). If capture is impossible,
  rebuild the screen in React exactly as it is (no invented fields).
- Data must be **fictional**: Sudanese names, medical products, SDG amounts, sample rate 5,000 SDG = 1 USD.

## Specification

| Item | Value |
|---|---|
| Resolution / fps | 1920×1080, 30 fps |
| Length | 30–90 s (split bigger features) |
| Output | `videos/out/<NN>-<feature-id>.mp4` (H.264) |
| Text | Arabic, `dir="rtl"`, Cairo or Tajawal via `@remotion/google-fonts` |
| Audio | none; on-screen captions |

Structure: title card (3–4 s, Arabic + English) → purpose (5 s) → step-by-step walkthrough with highlights and captions →
business rules → at least one error case and how to fix it → end card (3 s).

Layout: `src/Root.tsx` (one `<Composition>` per feature), `src/components/` (TitleCard, Caption, Highlight, Cursor, EndCard),
`src/theme.ts`, `src/features/<FeatureName>.tsx`.

## Done checklist (per video)

1. Storyboard (scenes, durations, captions) presented with the feature summary.
2. `npx remotion still` for each scene, checked: RTL correct, Arabic not cut off, numbers match the real calculation.
3. `npx remotion render <id> out/<NN>-<feature-id>.mp4`.
4. Report: path, length, scene list.

## Planned videos

01 Customer selection · 02 Items and bonus · 03 Invoice discount · 04 Tabs and drafts · 05 Same product in two drafts ·
06 Payments and split payments · 07 Currency and amount in words · 08 Confirmation · 09 Returns · 10 A4 printing
(after the custom template). Incoming cheques (R7) will likely need its own video; to confirm.
