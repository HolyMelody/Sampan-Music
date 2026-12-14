# Lyrics regression fixture

Run dotnet run --project tests/lyrics-regression/lyrics-regression.csproj. The prepare target extracts the production parsing and source-priority methods into an isolated console harness. It uses local JSON and injected delegates, so it requires no network or credentials.
