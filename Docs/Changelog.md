# Changelog

## AI configuration foundation

- Added a strict, versioned soundProfile / djPlan JSON contract, preview-and-apply service, atomic local snapshot storage, explicitly invoked API provider, and Windows Credential Locker key storage.
- Imports and provider responses pass through the same allowlisted validation and preview flow. Apply and undo use runtime rollback if a setting update fails.
