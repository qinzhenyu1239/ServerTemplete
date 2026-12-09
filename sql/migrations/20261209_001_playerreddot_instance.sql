-- Upgrade playerreddot in an existing schema.
SET @playerreddot_instance_ddl = IF(
  EXISTS (
    SELECT 1 FROM information_schema.COLUMNS
    WHERE TABLE_SCHEMA = DATABASE() AND TABLE_NAME = 'playerreddot' AND COLUMN_NAME = 'instanceId'
  ),
  'SELECT 1',
  'ALTER TABLE `playerreddot` ADD COLUMN `instanceId` bigint NOT NULL DEFAULT 0 COMMENT ''实例ID，0表示汇总，邮件使用邮件ID'' AFTER `nodeId`, DROP PRIMARY KEY, ADD PRIMARY KEY (`playerId`,`nodeId`,`instanceId`)'
);
PREPARE playerreddot_instance_stmt FROM @playerreddot_instance_ddl;
EXECUTE playerreddot_instance_stmt;
DEALLOCATE PREPARE playerreddot_instance_stmt;
