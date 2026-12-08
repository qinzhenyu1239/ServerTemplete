-- Preserve existing progress if the migration was already applied.
SET @guide_progress_ddl = IF(
  EXISTS(SELECT 1 FROM information_schema.COLUMNS
         WHERE TABLE_SCHEMA=DATABASE() AND TABLE_NAME='player' AND COLUMN_NAME='last_completed_guide_step'),
  'SELECT 1',
  'ALTER TABLE `player` ADD COLUMN `last_completed_guide_step` int(11) NOT NULL DEFAULT -1 COMMENT ''最后完成的新手引导步骤ID，-1表示未开始'' AFTER `resonanceLevel`'
);
PREPARE guide_progress_statement FROM @guide_progress_ddl;
EXECUTE guide_progress_statement;
DEALLOCATE PREPARE guide_progress_statement;
