# Contributing to Halcyon

Thanks for your interest. Bug reports, ideas and pull requests are all welcome.

## Reporting bugs and ideas

[Open an issue](../../issues/new/choose) and pick a form. For anything that could put people's data at risk, [report it privately](SECURITY.md) instead.

Problems inside web pages that also happen in Microsoft Edge usually come from the web engine, not Halcyon.

## Before you write code

For anything bigger than a small fix, open an issue first, so we can agree on the approach before you spend time on it. Some things are settled:

- **No AI features, no accounts, no telemetry.**
- **Nothing new goes over the network** unless it's listed in Settings → About and in the README, and can be turned off where that makes sense.
- **Halcyon doesn't restyle websites.** It styles what the browser itself draws.

## Making a change

1. Build and test with `dotnet build` and `dotnet test`. The [developer guide](docs/development.md) shows where things are.
2. Try it in a separate profile, so your own data stays out of it: set `HALCYON_DATA_DIR` to an empty folder before starting Halcyon.
3. Put logic that doesn't need a window in `Halcyon.Core`, with tests.
4. If you changed how something looks, check all four themes and a private window.
5. If you added a package, vendored code or a downloaded list, add it to `THIRD-PARTY-NOTICES.md`.
6. Open a pull request against `main`. CI builds it and runs the tests.

Your contribution will be under the [Mozilla Public License 2.0](LICENSE), like the rest of Halcyon.
