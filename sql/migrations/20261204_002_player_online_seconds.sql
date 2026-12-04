-- Apply to the selected game database.
SET @online_seconds_ddl = IF(
  EXISTS(SELECT 1 FROM information_schema.COLUMNS
    WHERE TABLE_SCHEMA=DATABASE() AND TABLE_NAME='player' AND COLUMN_NAME='online_seconds'),
  'SELECT 1',
  'ALTER TABLE `player` ADD COLUMN `online_seconds` bigint(20) unsigned NOT NULL DEFAULT ''0'' COMMENT ''角色累计在线时长，单位秒'' AFTER `createTime`');
PREPARE online_seconds_stmt FROM @online_seconds_ddl;
EXECUTE online_seconds_stmt;
DEALLOCATE PREPARE online_seconds_stmt;
