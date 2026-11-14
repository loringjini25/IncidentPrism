# SQL recovery and rollback

The pilot targets are a one-hour recovery point and four-hour recovery time. Back up SQL Server, Seq, configuration, and the encrypted session key ring independently. Store backups outside source control, with restricted service-account permissions and an off-host encrypted copy. Make restore testing independent of the primary storage system.

Use Full recovery with a scheduled full backup and transaction-log backups every 15 minutes when point-in-time recovery is required. Establish the log chain with a normal full backup after setting Full recovery. A daily differential can shorten restore time when full backups are less frequent. Under Simple recovery, omit log backups and choose a full/differential schedule that meets the required point. Monitor missing or failed log backups, storage growth and backup age.

Use `deploy/sql/Invoke-Maintenance.ps1` with an explicit server and database, server-side paths and a dedicated account. The tool uses encrypted SQL transport, refuses system catalogs, defaults retention to preview and requires `-Apply` for backup and restore. Full, differential and log backups use checksum. The standalone restore command consumes a full backup and refuses an existing database or destination files.

```powershell
./deploy/sql/Invoke-Maintenance.ps1 -Operation Backup -Server <sql-host> -Database <target> -BackupPath <absolute-server-path> -Apply
./deploy/sql/Invoke-Maintenance.ps1 -Operation Verify -Server <sql-host> -Database <target> -BackupPath <absolute-server-path>
./deploy/sql/Invoke-Maintenance.ps1 -Operation Restore -Server <sql-host> -Database OpsPilot_Restore_drill -BackupPath <absolute-server-path> -DataPath <new-mdf> -LogPath <new-ldf> -LogicalData <logical-data> -LogicalLog <logical-log> -Apply
```

For recovery through a differential or log chain, identify the media headers and sequence. Restore the full to new files with `NORECOVERY`, apply a compatible latest differential with `NORECOVERY`, and apply ordered logs with `NORECOVERY` through the approved recovery point. Apply `STOPAT` with the final log where appropriate, then `WITH RECOVERY`. Validate with `DBCC CHECKDB` and compare known markers and audit entries. For a migration rollback, keep the source database intact and explicitly switch the application after the separate target is verified. Reconnect Seq and restart workers only after reviewing restored watermarks, pending jobs and uncertain reservations. Keep on-demand AI disabled until replay implications are understood.

Two local disposable drills restored a checksum-verified full backup into a new database in 283–372 ms including integrity verification. The backup contained the pre-change marker and excluded the later change. These drills establish the tested recoverable point. Off-host retrieval, log-chain restoration, production-scale recovery, and the full RPO/RTO remain unverified. A restored SQL citation may point to Seq telemetry that has expired. SQL backups contain references rather than the Seq event store. [SQL Server point-in-time recovery](https://learn.microsoft.com/en-us/sql/relational-databases/backup-restore/restore-a-sql-server-database-to-a-point-in-time-full-recovery-model)
