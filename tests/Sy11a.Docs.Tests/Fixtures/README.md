# glob13 fixture

`glob13-links.json` is the ground truth of `InstructionWalkTests` (#901): the layout of a scratch tree (directories, files, symbolic
links with their relative targets) and 35 patterns with the exact sorted match list that npm glob 13.0.5 returned on Node 24.15.0 with
`{dot: true, follow: false, nodir: true}`, the options opencode v1.19.4 uses for the `instructions` of `opencode.json`.

`glob13-gen.mjs` is the generator that produced it (2026-10-27). Do not edit the JSON by hand; regenerate it with the generator.
