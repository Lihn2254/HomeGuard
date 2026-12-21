# testdata

Shared fixtures used by the client tests (xUnit) and, from phase 2, the hub tests (Vitest). Both implementations must give the same verdict on every file.

- `policies/valid/`: policies that must load.
- `policies/invalid/`: policies that must be rejected, one defect per file.
- `policies/invalid-expectations.json`: for each invalid file, the stage that must reject it and the JSON Pointer of the offending value:
  - `parse`: not strict JSON (comments, trailing commas, duplicate property names and invalid UTF-8 are all rejected).
  - `schema`: fails `schema/policy.schema.json`.
  - `semantic`: schema-valid, but breaks a rule the schema cannot express. Current rules: no two domain rules for the same domain; an `originalFileName` may not name a protected Windows or HomeGuard process, and a `publisher` or `packageFamilyName` may not name Windows itself or its shell (lists in `client/HomeGuard.Core/Safety/ProtectedProcesses.cs`).
- `policies/valid/vm-app-blocking.json` is also the policy for the M4 checks in the test VM (`installer/dev/README.md`); `Publish.ps1` ships it as `app-blocking-test-policy.json`.
- `policies/valid/vm-web-blocking.json` is the policy for the M5 checks; shipped as `web-blocking-test-policy.json`.
- `hosts/`: hosts-file merge fixtures (M5). Each `<name>.input` must become `<name>.expected` when the section for `example.com` (with `www.`) is merged in. Stored byte-for-byte (see `.gitattributes`): line endings, BOM and non-UTF-8 bytes are part of the test.
