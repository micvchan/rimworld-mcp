## What this changes

<!-- One or two sentences. Link the issue if there is one. -->

## Which server

- [ ] `rimworld-log`
- [ ] `rimworld-loadout`
- [ ] `rimworld-build`
- [ ] docs / CI / packaging only

## How you verified it

<!-- Not "it compiles". What did you run it against, and what did the output show? -->

## Checklist

- [ ] `dotnet build -c Release` passes for every project I touched
- [ ] No new dependency on network access at runtime
- [ ] No RimWorld game files, mod DLLs or third-party binaries added to the repo
- [ ] If the change alters a tool's output shape, the README table is updated
- [ ] If paths or environment variables changed, `config` still reports them correctly
