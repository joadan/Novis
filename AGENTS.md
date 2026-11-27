# Novis

A .NET job scheduler (working name). `Design.md` is the design (the owner's document): read it
before adding or changing features. Record where the code differs from it in
`docs/implementation-notes.md`, not in `Design.md`.

## Status

Early design. Core contracts are in `src/Novis`, with an in-memory store
(`Novis.Storage.InMemory`) and the Scheduler role (`Novis.Scheduling`, not yet wired into DI);
decisions and open questions are in
`docs/implementation-notes.md`. Build with `dotnet build` and test with `dotnet test` from the repo
root (xUnit v3 on Microsoft.Testing.Platform, opted into through `global.json`).

## Git

- Work on a branch and open a PR against `master` once a remote exists.
