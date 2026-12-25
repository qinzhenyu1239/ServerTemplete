-- 只读。先选中目标游戏库，在压测前后分别保存结果。已在 MySQL 26.10 验证。
-- 连接、刷盘和日志指标属于整个实例。语句统计按执行时的默认库过滤。
SELECT NOW(6) AS sampled_at, VERSION() AS mysql_version, @@port AS port,
       DATABASE() AS game_db, @@GLOBAL.log_bin AS log_bin,
       @@GLOBAL.sync_binlog AS sync_binlog,
       @@GLOBAL.innodb_flush_log_at_trx_commit AS flush_at_commit,
       @@GLOBAL.innodb_doublewrite AS doublewrite,
       @@GLOBAL.innodb_buffer_pool_size AS buffer_bytes,
       @@GLOBAL.innodb_redo_log_capacity AS redo_bytes,
       @@GLOBAL.innodb_io_capacity AS io_capacity,
       @@GLOBAL.innodb_io_capacity_max AS io_capacity_max,
       @@GLOBAL.innodb_log_writer_threads AS log_writer_threads,
       @@GLOBAL.binlog_group_commit_sync_delay AS binlog_delay_us,
       @@GLOBAL.binlog_group_commit_sync_no_delay_count AS binlog_delay_cutoff;

SELECT VARIABLE_NAME, VARIABLE_VALUE
FROM performance_schema.global_status
WHERE VARIABLE_NAME IN (
    'Uptime', 'Threads_running', 'Innodb_log_waits', 'Innodb_log_writes',
    'Innodb_os_log_fsyncs', 'Innodb_data_fsyncs', 'Innodb_buffer_pool_wait_free',
    'Innodb_buffer_pool_pages_total', 'Innodb_buffer_pool_pages_dirty',
    'Innodb_buffer_pool_pages_flushed', 'Innodb_buffer_pool_reads',
    'Innodb_redo_log_capacity_resized', 'Innodb_redo_log_logical_size',
    'Innodb_redo_log_resize_status', 'Innodb_redo_log_current_lsn',
    'Innodb_redo_log_checkpoint_lsn', 'Innodb_redo_log_flushed_to_disk_lsn',
    'Performance_schema_digest_lost'
)
ORDER BY VARIABLE_NAME;

SELECT COUNT(*) AS sessions_waiting_for_commit
FROM performance_schema.threads
WHERE PROCESSLIST_DB = DATABASE() AND PROCESSLIST_STATE = 'waiting for handler commit';

-- 仅统计显式 COMMIT。单条自动提交的写入包含在对应 DML 的耗时中。
SELECT COUNT_STAR AS explicit_commits, SUM_ERRORS AS errors,
       ROUND(SUM_TIMER_WAIT / 1e12, 3) AS total_seconds,
       ROUND(AVG_TIMER_WAIT / 1e9, 3) AS avg_ms,
       ROUND(QUANTILE_99 / 1e9, 3) AS p99_ms, FIRST_SEEN, LAST_SEEN
FROM performance_schema.events_statements_summary_by_digest
WHERE SCHEMA_NAME = DATABASE() AND DIGEST_TEXT = 'COMMIT';

-- 归一化语句摘要，不收集实际玩家 ID、请求内容或 SQL 参数。
SELECT LEFT(DIGEST_TEXT, 160) AS statement_pattern,
       COUNT_STAR AS calls, SUM_ROWS_AFFECTED AS affected_rows, SUM_ERRORS AS errors,
       ROUND(SUM_TIMER_WAIT / 1e12, 3) AS total_seconds,
       ROUND(AVG_TIMER_WAIT / 1e9, 3) AS avg_ms,
       ROUND(QUANTILE_99 / 1e9, 3) AS p99_ms
FROM performance_schema.events_statements_summary_by_digest
WHERE SCHEMA_NAME = DATABASE() AND DIGEST_TEXT REGEXP '^(INSERT|UPDATE|DELETE|REPLACE) '
ORDER BY SUM_TIMER_WAIT DESC LIMIT 20;

SELECT NAME, COUNT AS observed_count FROM information_schema.innodb_metrics
WHERE NAME IN ('lock_deadlocks', 'lock_timeouts');
