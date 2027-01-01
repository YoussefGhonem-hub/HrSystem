# Security checklist: OWASP ASVS 4.0 Level 1 (P13)

Reviewed 2027-01-01 against the code on `dev` after P13. ✅ met · ⚠️ partly met · ❌ open · 👤 needs the owner or the server.
Each ✅ names the test or the code that shows it.

| # | Area | Status | Evidence / what is left |
|---|---|---|---|
| V1 | Architecture | ✅ | Tenant and branch isolation are enforced in the data layer (query filters, write guard MT-07), not the UI. Permission matrix: `PHASES_ROADMAP.md` §10. |
| V2.1 | Password rules | ⚠️ | Identity defaults: 6+ characters with upper, lower, digit and symbol; the mobile app checks the same rules. **ASVS L1 asks for 12+ characters and a breached-password check (V2.1.1, V2.1.7).** Raising the minimum is a business decision: it applies at the next password change, and the web and mobile rules must change with it. |
| V2.2 | Brute force | ✅ | Lockout after 5 failures for 15 min (`Login_Locked_After_N_Failures`); per-IP limit on password endpoints (`Login_Rate_Limited_429`). |
| V2.5 | Credential recovery | ✅ | D-10: HR sets a one-time temporary password, and the user must change it first (`MustChangePasswordMiddleware`). No e-mail links to steal. |
| V2.10 | Service secrets | ⚠️👤 | No secret in the repo since SEC-01 (`Docs/SECRETS.md`); the API refuses to start without them. **Rotating the old values and rewriting git history are on the owner (SEC-01).** |
| V3 | Sessions | ✅ | JWT of 30 minutes; refresh tokens rotated and single-use, revoked at logout; old ones cleaned daily (P12 job). The web keeps the access token in browser storage. That is acceptable with the CSP of the web host, and moving to cookies is a possible later step. |
| V4.1 | Access control on the server | ✅ | Every controller has a policy (`AuthorizationMatrixTests`); role gates (`RoleGateTests`); IDOR across tenants and branches (`Tenancy*`, `*ScopeTests`). |
| V4.2 | Operation-level access | ✅ | Self-approval and own-salary blocks, D-08 (HR Specialist sees no salaries), request decision rules (P5 tests). |
| V4.3 | Admin interfaces | ✅ | Hangfire dashboard for SuperAdmin only; Swagger off in Production (`Swagger_404_In_Production`). |
| V5.1 | Input validation | ✅ | FluentValidation on commands; page size clamped to 100 (`PageSize_Clamped_To_100`); English number parsing whatever the UI language (FE-28). |
| V5.3 | Injection | ✅ | EF Core parameterised queries only; no raw SQL built from input. |
| V7.1 | Logging | ✅ | P13: JSON logs with CorrelationId, UserId, TenantId; passwords and tokens are never logged. Audit log of data changes (P9). |
| V7.4 | Error handling | ✅ | Outside Development an error never returns internals (`Error_Response_In_Production_Has_No_Internal_Message`). |
| V8 | Data protection | ⚠️ | Salaries hidden from HR Specialists (D-08); documents in S3 behind short-lived pre-signed URLs, with one folder per organization (MT-12). Security headers, including `Referrer-Policy: no-referrer`, are on every response. |
| V9 | Communications (TLS) | ❌👤 | **The current API host answers over plain HTTP.** HSTS and the HTTPS redirect are in place for when TLS is on. The owner must install a certificate and point the web app (`PROD_API_BASE_URL`) and the mobile app at `https://`. |
| V10 | Malicious code | ✅ | No dynamic code loading; dependencies from NuGet / npm / pub only. |
| V12 | Files | ✅ | Every upload is checked for type and size (10 MB) before the handler runs (SEC-29, `FileUploadBehavior`). The content type comes from the extension, never the client. Uploads are rate-limited per user (`Upload_Rate_Limited`). |
| V13 | API | ✅ | CORS limited to `Cors:AllowedOrigins`, fail closed (`Cors_Rejects_Unknown_Origin`); general per-user limit (`General_Rate_Limit_Counts_Per_User`); JSON only. |
| V14.2 | Dependencies | ⚠️ | No automated vulnerability scan yet; `dotnet list package --vulnerable` and `npm audit` belong in the CI the owner sets up. |
| V14.3 | No debug on servers | ✅ | Demo data only in Development with a flag (`Production_Startup_Twice_Creates_No_Demo_Data_And_Changes_No_Existing_Rows`); developer exception pages are not used. |
| V14.4 | HTTP security headers | ✅ | `X-Content-Type-Options`, `X-Frame-Options: DENY`, `Content-Security-Policy: default-src 'none'`, `Referrer-Policy`, `Permissions-Policy`, HSTS on servers, no `Server` header (`Response_Has_Security_Headers`). |
| V14.5 | Host and origin checks | ✅ | CORS as above. `AllowedHosts` can be narrowed on the server if the host is fixed. |

## Open items

1. **TLS on the API** (V9) 👤: the largest gap.
2. **Password length 12+ and breached-password check** (V2.1): needs the owner's decision.
3. **Secret rotation and git history** (V2.10) 👤: SEC-01.
4. **Dependency scanning in CI** (V14.2) 👤.
