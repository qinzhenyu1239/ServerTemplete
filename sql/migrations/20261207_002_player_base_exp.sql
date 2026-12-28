-- 旧服补齐基地经验，保留已有等级和经验。
SELECT COUNT(*), MAX(IS_NULLABLE = 'YES'),
       MAX(DATA_TYPE = 'bigint' AND COLUMN_TYPE NOT LIKE '%unsigned%'
           AND IS_NULLABLE = 'NO' AND COLUMN_DEFAULT = '0')
INTO @base_exp_exists, @base_exp_nullable, @base_exp_valid
FROM information_schema.COLUMNS
WHERE TABLE_SCHEMA = DATABASE() AND TABLE_NAME = 'player' AND COLUMN_NAME = 'base_exp';

SET @base_exp_ddl = IF(@base_exp_nullable,
  'UPDATE `player` SET `base_exp` = 0 WHERE `base_exp` IS NULL', 'SELECT 1');
PREPARE base_exp_statement FROM @base_exp_ddl;
EXECUTE base_exp_statement;
DEALLOCATE PREPARE base_exp_statement;

SET @base_exp_ddl = IF(@base_exp_valid, 'SELECT 1',
  CONCAT('ALTER TABLE `player` ', IF(@base_exp_exists, 'MODIFY', 'ADD'),
         ' COLUMN `base_exp` bigint NOT NULL DEFAULT 0 COMMENT ''当前基地等级内的剩余经验'' AFTER `baseLevel`'));
PREPARE base_exp_statement FROM @base_exp_ddl;
EXECUTE base_exp_statement;
DEALLOCATE PREPARE base_exp_statement;
