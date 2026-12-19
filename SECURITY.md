# Security Policy

## Supported Versions

Security fixes are applied to the default branch (`master`) targeting `.NET 10` (`net10.0`).

| Version / Branch | Supported |
| :--- | :---: |
| `master` (`.NET 10`) | Yes |

## Reporting a Vulnerability

**Please do not report security vulnerabilities through public GitHub issues, discussions, or pull requests.**

Instead, please report them privately using **GitHub Private Vulnerability Reporting**:

1. Navigate to the repository's **Security** tab.
2. Select **Advisories** -> **Report a vulnerability**.
3. Provide a clear description of the issue, reproduction steps, affected modules/endpoints, and potential impact.

### Response Expectations

- **Initial acknowledgment**: Within 3 business days.
- **Triage & remediation plan**: Within 7 business days for verified High/Critical issues.
- **Coordinated disclosure**: We will coordinate fix verification and disclosure timing with the reporter once a patch is merged.

## Built-In Security Controls

NorthStarRebuilt enforces automated security checks in Continuous Integration on every pull request and push to `master`:

- **Dependency Supply Chain**: Locked NuGet restores (`--locked-mode`), package source mapping (`NuGet.config`), and `NuGetAudit` failing builds on High/Critical direct and transitive advisories (`NU1903`/`NU1904`).
- **Application Security Suite**: Mandatory `NorthStar.Security.Tests` validating JWT/RBAC, MFA/TOTP, CORS, rate limiting, security headers, webhook verification, and sensitive-data log redaction.
- **Static Analysis (SAST)**: `.NET 10` Roslyn Security Analyzers (`AnalysisModeSecurity=All`, SARIF 2.1) and CodeQL (`csharp`).
- **Secret Detection**: Full-history Gitleaks scanning plus GitHub Secret Scanning & Push Protection.
- **Container & IaC Security**: Non-root runtime container (`USER $APP_UID`), Trivy vulnerability and misconfiguration scanning (`HIGH,CRITICAL`), and CycloneDX SBOM generation.
