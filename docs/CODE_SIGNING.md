# Code signing policy

Signing is pending enrollment. Version 1.8.0 shipped unsigned before enrollment. On 2026-12-30 the repository owner explicitly approved unsigned releases 1.8.1, 1.8.2 and 1.8.3 only (the latter two approved separately), after the full Debug and Release build and test gate, package verification, and final checksum generation. Both the installer and portable distribution must disclose that they are unsigned. The approval is exhausted after the 1.8.3 release. No subsequent unsigned release is authorized under it. This exception does not authorize another version or replace explicit publication approval. All subsequent Windows releases require verified signatures. Unverified local test builds remain unsigned and are not distributable. A release is signed only when Windows verifies the actual files.

The repository owner [MrGiperTroll](https://github.com/MrGiperTroll) maintains the project and reviews contributions. The owner must designate trusted signing approvers in the protected windows-signing environment and in SignPath before enabling production. Require MFA for repository and signing access and manual review of every signing request. Review the [privacy notice](../SECURITY.md#privacy--local-data) and third-party licenses before enrollment.

## Release review

The repository owner reviews changes from outside contributors, including generated code, and checks the source, licenses, build scripts and network behavior before requesting signatures. The production approver must inspect the workflow run and commit before approving each request. Record the designated people or GitHub groups here before enabling signing.

After approval, publish the following attribution with the signing roles and the privacy notice on the policy page.

> Free code signing provided by [SignPath.io](https://signpath.io), certificate by [SignPath Foundation](https://signpath.org)

## Before the first signed release

- Check the [component inventory and outstanding artwork review](SIGNPATH_REVIEW.md). Verify Licenses and Privacy.txt in both final distributions.
- Smoke-test the installer notice and optional Discord task on a fresh account. Check that upgrades preserve both choices. Verify the privacy notice against the current proxy implementation.
- Document the project history and existing releases for the Foundation's reputation review. Confirm MFA and the actual approvers. Ensure the public release page links here.

## One-time setup

1. Check [eligibility and terms](https://signpath.org/terms), then [apply](https://signpath.org/apply). Confirm roles, privacy disclosures and the required foundation attribution after approval. Link this policy from every release page.
2. Connect the SignPath GitHub app to this repository. Require trusted GitHub Actions builds from reviewed main and manual production approval. Configure two ZIP artifact configurations, one for Zenith Launcher.exe and one for ZenithLauncher_Setup_v*.exe. Enforce product Zenith Launcher, matching release versions, Authenticode and trusted timestamping. Do not sign unrelated binaries.
3. Restrict the GitHub environment windows-signing to protected main with required reviewers. Set SIGNPATH_API_TOKEN as an environment secret. Set SIGNPATH_ORGANIZATION_ID, SIGNPATH_PROJECT_SLUG, SIGNPATH_SIGNING_POLICY_SLUG, SIGNPATH_APP_CONFIG_SLUG, SIGNPATH_INSTALLER_CONFIG_SLUG and SIGNPATH_SIGNER_SUBJECT as environment variables. Obtain the exact certificate subject from the approved signing service. Never infer it from a downloaded installer.
4. Run Signed Windows release on main. Review the commit and both requests. Verify the signed application before packaging. After setup signing verify both timestamps, certificate subjects and file versions and compare the portable executable to the signed application. Generate checksums last.
5. Publish only the three files from verified-windows-release after explicit release authorization. Never publish interim artifacts. If either request fails or expires, restart from a clean runner.

Local testing uses installer/Build-Installer.ps1 with Inno Setup 6. Output goes to bin/unsigned-local. Local builds can work offline with the SDK and packages already cached. Production signing requires the online service.
