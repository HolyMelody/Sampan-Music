# Real unpackaged settings persistence harness

Prepared from branch `codex/sampan-ai-config`, production baseline HEAD `3105e5efeb3a74fd75aab6fe83d2a0645915dc20`. This directory is an independent test-only follow-up. It has not been built or run: the coordinator's shared-machine pause remains in effect. There is no passing result to report yet.

## Scope and isolation

The project links the actual production `Services/LocalSettingsService.cs`, `ILocalSettingsService`, `LocalSettingsOptions`, `LocalSettingsAIConfigurationStore`, DTO/source-generated JSON context, codec and configuration service. It does not copy or replace the service implementation. All production files remain unchanged by this commit.

At runtime it creates `Path.GetTempPath()/Sampan-ai-settings-persistence-<unique GUID>/`. Every case gets a validated child directory. An absolute `ApplicationDataFolder` option makes the production service use that directory instead of the real LocalApplicationData folder. Test artifacts are retained and their unique root is printed. No real settings, credentials, audio, application packages or user files are opened or deleted. Run on Windows: the locked-destination case depends on Windows `FileShare` semantics.

No NuGet/package dependencies are added. The project targets the existing .NET 10 SDK. PlatformStubs.cs supplies only these compilation seams:

- Options and logging types: minimal interfaces/no-op logger, with errors retained in memory.
- Json helper: standard System.Text.Json instead of the app's unrelated source-generation graph. Before/after serialization hooks schedule races deterministically. The hooks do not replace file operations, write locks, generations, retries, rollback, atomic replacement or reload.
- RuntimeHelper: always unpackaged.
- WinRT storage types: compilation-only stubs whose entry points throw. They are never a test substitute for real ApplicationDataCompositeValue behavior.

The AI codec/store still use the linked production source-generated JSON context. There are no HTTP sends or Credential Locker calls. A minimal capture-only runtime checks that invalid stored AI data never reaches runtime application. This cannot prove WinUI ActivationService behavior or that the player window appears after initialization failure.

## Prepared cases

1. Ordinary settings plus strict raw JSON save, unrelated key retention and a fresh service instance reloading the actual file.
2. Real AI store batch mapping to the ten actual AI/legacy persistence keys, plus new-instance reload of scalar keys, EQ arrays and AI metadata. This checks the persistence mapping, not the static Settings/UI projection.
3. Invalid JSON in one batch member leaves memory and disk unchanged.
4. A held destination without FileShare.Delete makes strict replacement fail; memory/file remain prior values, temporary file is removed, and a retry after releasing the handle succeeds and reloads.
5. A corrupt initial LocalSettings file yields legacy defaults, strict reads/writes reject, ordinary save does not overwrite the bytes, and no temporary output remains.
6. Future storeVersion, unknown stored fields and duplicate stored fields are rejected and preserved. AI service initialization exposes InitializationError and does not invoke runtime apply.
7. An older ordinary write delayed before serialization cannot replace a newer completed batch.
8. An ordinary manual write started while a batch is waiting inside dictionary serialization must remain authoritative after the batch finishes. This is an intentional regression assertion; see the defect below.
9. Concurrent batches reload with matching generation/value pairs rather than a mixed set.

The runner continues after failures, prints all results and returns nonzero if any fail. Gates time out after 30 seconds; no timing sleeps select the winner. A lost gate releases pending work in finally blocks.

## Static defect recorded, production not modified

At original production baseline `3105e5e`, `SaveSettingAsync` captures `_keyGenerations[key]` before serialization. `SaveRawJsonSettingsAtomicallyAsync` increments that generation only after the batch file replacement. Any ordinary write started during the batch's await window captures the old generation, waits for `_writeLock`, then sees a mismatch and silently returns. A later manual write can therefore be dropped.

Case 8 prepares this exact schedule: batch holds `_writeLock` and awaits the Json dictionary hook; ordinary save starts, captures the old generation and completes its own serialization; batch resumes, writes and increments generation; ordinary acquires the lock and is skipped. Expected behavior is `manual-later`; static analysis predicts the original baseline file reloads `batch`. This prediction is not an executed result. The earlier AI service conflict-repair path may repair some callers, but does not make the general LocalSettingsService ordering safe. No test waives the defect. The initial test-only commit did not include production changes.

## Subsequent production fix, still unrun

A separate authorized follow-up changes the production ordering. Every ordinary or batch request receives a monotonically increasing sequence before its first await. While holding the existing write lock, each successful batch records its request sequence per key, not a counter increment at completion. A later ordinary request therefore has a greater sequence and is retained; a delayed older ordinary request has a smaller sequence and is skipped. Ordinary writes also record their accepted sequence after the existing best-effort persistence path; legacy error-swallowing semantics are unchanged. If a whole strict batch was overtaken by a newer committed write before acquiring the lock, it throws before mutating any member, rather than silently writing a mixed transaction. Strict batch failure leaves watermarks unchanged.

Static schedule: batch B gets sequence 2 and waits holding the lock; manual O gets sequence 3; B records 2 after replacing the file; O sees 2 is less than 3 and saves. Conversely, delayed O with sequence 2 sees a later B's committed 3 and cannot overwrite it. The suite including case 8 remains unchanged. Neither compilation nor execution has been performed for this fix; its exact commit hash is supplied separately in the handoff.

## Central validation commands, after the pause is lifted

From the checkout root in PowerShell 7:

```powershell
$sdk = 'D:/Melody/.tools/dotnet-sdk-10.0.405/dotnet.exe'
& $sdk restore tests/ai-settings-persistence/ai-settings-persistence.csproj
& $sdk run --project tests/ai-settings-persistence/ai-settings-persistence.csproj --no-restore
```

Do not treat an empty/no-run result as success. Save the command exit code and complete output, including the retained TEMP root. The initial test-only commit is expected to expose the recorded race against its original production baseline. Run the unchanged cases against the production fix too and update the report using actual results.

## Integration

This test-only commit follows `3105e5e`; cherry-pick its exact hash supplied in the handoff after the configuration core is integrated. A1 native/paused-EQ commits are not needed to compile this harness because the platform runtime/Playback files are not linked. A3 UI and the coordinator's Provider changes are outside this directory and may be merged independently.

```powershell
git cherry-pick <test-harness-commit-from-handoff>
git diff --check
```

No claims are made about real WinRT Composite limits/atomicity, PasswordVault/key replacement, native EQ, physical output, crash/power-loss durability or WinUI startup. These require their own centralized validation.
