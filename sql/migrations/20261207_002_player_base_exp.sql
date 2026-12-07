-- Apply to the selected game database. Existing levels and inventory balances are preserved.
SET @base_exp_ddl = IF(
  EXISTS(SELECT 1 FROM information_schema.COLUMNS
         WHERE TABLE_SCHEMA=DATABASE() AND TABLE_NAME='player' AND COLUMN_NAME='base_exp'),
  'SELECT 1',
  'ALTER TABLE `player` ADD COLUMN `base_exp` bigint NOT NULL DEFAULT 0 COMMENT ''当前基地等级内的剩余经验'' AFTER `baseLevel`'
);
PREPARE base_exp_statement FROM @base_exp_ddl;
EXECUTE base_exp_statement;
DEALLOCATE PREPARE base_exp_statement;
