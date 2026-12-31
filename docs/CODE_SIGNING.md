# Code signing policy

Zenith has not enrolled in production signing. Windows distributions of 1.8.0 through 1.8.4 were unsigned. The owner separately authorized **1.8.5 only** to ship without an Authenticode signature, after the full Debug and Release checks, package verification and final checksums. This applies to the installer and the launcher inside the portable ZIP; both must be identified as unsigned on the release page. The 1.8.5 exception does not authorize later unsigned releases. The owner separately authorized **1.8.6 only** without Windows Authenticode, conditional on reviewed project-signed update metadata, strict build/test and package checks, final checksums and explicit publication. Its installer and portable executable remain Windows-unsigned; the project signature authenticates Setup metadata for the pinned launcher, not a Windows publisher or the portable archive. The five release assets are Setup, portable ZIP, SHA256SUMS.txt, UpdateManifest.json and UpdateManifest.sig from the reviewed protected GitHub workflow. This exception does not authorize later versions without Windows signing; obtain new explicit approval until Authenticode is available. A local test build is not a release.

For **1.8.7 only**, the owner approved Windows-unsigned packages subject to the protected project metadata signature, strict tests, verification of the exact candidate and separate publication approval. Both the installer and portable executable must be disclosed as unsigned. The project signature covers installer metadata only. This exception does not extend to later versions.

For **1.8.8 only**, the owner approved Windows-unsigned Setup and portable launcher packages, conditional on the protected project metadata signature, strict Debug and Release build/test checks and Worker tests, verified exact candidate and final checksums, the installed 1.8.7-to-1.8.8 upgrade test, and separate explicit publication approval. The owner must manually review the protected signing workflow approval for the exact reviewed commit, version and candidate digests. Both Windows executables must be disclosed as unsigned. The project signature authenticates installer metadata only, not a Windows publisher or the portable ZIP. This exception does not extend to later versions.

For the project update metadata trust anchor and the separate protected update-signing workflow, see [Project update metadata signing](UPDATE_MANIFEST_SIGNING.md). Initial migration from 1.8.5 and older requires a manually verified download because those clients do not contain the project key. Do not claim SignPath approval or Windows signature status based on the project's metadata.

The repository owner [MrGiperTroll](https://github.com/MrGiperTroll) maintains the project and reviews contributions. The owner must designate trusted signing approvers in the protected windows-signing environment and in SignPath before enabling production. The owner confirmed GitHub two-factor authentication is enabled. Confirm MFA for all other team members, enable SignPath MFA after enrollment and require manual review of every signing request. Review the [installer privacy notice](../installer/Privacy.txt), [service privacy policies](../SECURITY.md#service-privacy-policies) and third-party licenses before enrollment.

## Release review

The repository owner reviews changes from outside contributors, including generated code, and checks the source, licenses, build scripts and network behavior before requesting signatures. The production approver must inspect the workflow run and commit before approving each request. Record the designated people or GitHub groups here before enabling signing.

After approval, publish the following attribution with the signing roles and the privacy notice on the policy page.

> Free code signing provided by [SignPath.io](https://signpath.io), certificate by [SignPath Foundation](https://signpath.org)

## Before the first signed release

- Check the [component inventory and outstanding artwork review](SIGNPATH_REVIEW.md). Verify Licenses and Privacy.txt in both final distributions.
- Smoke-test the installer notice and optional Discord task on a fresh account. Check that upgrades preserve both choices. Crash Doctor now diagnoses locally without a cloud AI service. Confirm the actual deployed Worker no longer exposes the removed diagnostic routes before describing the server-side removal as complete.
- Link public releases and independent evidence of real-world use for the Foundation's discretionary reputation review; CI and release counts do not establish it. Confirm account ownership, MFA, authors, reviewers and production approvers with the people who hold those roles. Link this policy from the project home page and release page.

## One-time setup

1. Check [eligibility and terms](https://signpath.org/terms), then [apply](https://signpath.org/apply). Confirm roles, privacy disclosures and the required foundation attribution after approval. Link this policy from every release page.
2. Follow the official [GitHub integration](https://docs.signpath.io/trusted-build-systems/github) and [origin verification](https://docs.signpath.io/origin-verification) instructions to connect the SignPath GitHub app to this repository. Have the owner verify that the GitHub App attests the actual repository and workflow run, then require trusted GitHub Actions builds from reviewed main and manual production approval. Configure two ZIP artifact configurations, one for Zenith Launcher.exe and one for ZenithLauncher_Setup_v*.exe. Enforce product Zenith Launcher, matching release versions, Authenticode and trusted timestamping. Do not sign unrelated binaries.
3. Restrict the GitHub environment windows-signing to protected main with required reviewers. Set SIGNPATH_API_TOKEN as an environment secret. Set SIGNPATH_ORGANIZATION_ID, SIGNPATH_PROJECT_SLUG, SIGNPATH_SIGNING_POLICY_SLUG, SIGNPATH_APP_CONFIG_SLUG, SIGNPATH_INSTALLER_CONFIG_SLUG and SIGNPATH_SIGNER_SUBJECT as environment variables. Obtain the exact certificate subject from the approved signing service. Never infer it from a downloaded installer.
4. Run Signed Windows release on main. Review the commit and both requests. Verify the signed application before packaging. After setup signing verify both timestamps, certificate subjects and file versions and compare the portable executable to the signed application. Generate checksums last.
5. Publish only the three files from verified-windows-release after explicit release authorization. Never publish interim artifacts. If either request fails or expires, restart from a clean runner.

Local testing uses installer/Build-Installer.ps1 with Inno Setup 6. Output goes to bin/unsigned-local. Local builds can work offline with the SDK and packages already cached. Production signing requires the online service.
