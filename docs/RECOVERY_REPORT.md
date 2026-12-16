# Deployment recovery

Run `scripts/veltrix.ps1 Doctor` with the same artifact path used to deploy the app. The report shows the ready deployment, agent session, and recent diagnostic status. Use `Stop -CloseDashboard` before running `Rollback` to select the previous validated deployment. Run `Start` to open the selected dashboard and agent.

If normal startup cannot read configuration, use `Start -SafeMode` for inspection. Keep the SQLite database and any matching WAL or SHM files together when making a backup. See the [build instructions](../BUILD_INSTRUCTIONS.md) and [setup guide](release/Setup%20Guide.html).