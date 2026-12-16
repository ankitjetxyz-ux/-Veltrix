# Security

Report a vulnerability privately using [GitHub's security advisory form](https://github.com/ankitjetxyz-ux/Veltrix/security/advisories/new). Include the Veltrix version, Windows version, the affected feature, and the minimum information needed to describe the issue. Remove personal file paths, app names, and other data you do not want to share.

## Trust boundaries

- Veltrix runs under the signed-in Windows user. Setup installs per user.
- The dashboard and agent communicate through local, same-user named pipes. The clients verify the peer process and session, and commands validate the protocol and arguments.
- Windows owns the Windows Hello prompt and credentials. Veltrix receives the verification result. App Lock acts on desktop windows and can only respond after a window appears. Use Windows account permissions for isolation between users.
- Profiles, UI preferences, and recent measurements are stored on the PC. An exported diagnostic report may contain device details and app identity. Review it before sharing.
- Release checksums verify that a download matches the published bytes. Installers are currently unsigned.