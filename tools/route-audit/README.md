# Route audit (P10)

Checks that every backend route has a caller in the web app (`hr`) or the mobile app,
or a written reason in `whitelist.json`.

1. Run the API and save `http://localhost:5206/swagger/v1/swagger.json`.
2. `python3 route_audit.py --swagger swagger.json --web ../../../hr/src/app --mobile ../../../mobile/lib`

The script fails when a new route has no caller and no reason, or when a whitelisted
route gained a caller (delete its entry). The regex is a heuristic: when it misses a
real caller, whitelist the route and say so in the reason.
