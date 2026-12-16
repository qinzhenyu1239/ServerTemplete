-- Time indexes for bounded resource history cleanup. No player records are removed by this migration.
SET @retention_ddl = (
  SELECT CASE
    WHEN COUNT(*)=1 AND MAX(column_name)='created_at' AND MAX(non_unique)=1 THEN 'SELECT 1'
    ELSE CONCAT('ALTER TABLE `player_item_recovery_record` ', IF(COUNT(*)>0,'DROP INDEX `idx_retention_created_at`, ',''),
                'ADD INDEX `idx_retention_created_at` (`created_at`), ALGORITHM=INPLACE, LOCK=NONE')
  END FROM information_schema.statistics
  WHERE table_schema=DATABASE() AND table_name='player_item_recovery_record' AND index_name='idx_retention_created_at'
);
PREPARE retention_stmt FROM @retention_ddl;
EXECUTE retention_stmt;
DEALLOCATE PREPARE retention_stmt;

SET @retention_ddl = (
  SELECT CASE
    WHEN COUNT(*)=1 AND MAX(column_name)='created_at' AND MAX(non_unique)=1 THEN 'SELECT 1'
    ELSE CONCAT('ALTER TABLE `player_sign_in_operation` ', IF(COUNT(*)>0,'DROP INDEX `idx_retention_created_at`, ',''),
                'ADD INDEX `idx_retention_created_at` (`created_at`), ALGORITHM=INPLACE, LOCK=NONE')
  END FROM information_schema.statistics
  WHERE table_schema=DATABASE() AND table_name='player_sign_in_operation' AND index_name='idx_retention_created_at'
);
PREPARE retention_stmt FROM @retention_ddl;
EXECUTE retention_stmt;
DEALLOCATE PREPARE retention_stmt;

SET @retention_ddl = (
  SELECT CASE
    WHEN COUNT(*)=1 AND MAX(column_name)='created_at' AND MAX(non_unique)=1 THEN 'SELECT 1'
    ELSE CONCAT('ALTER TABLE `player_gacha_record` ', IF(COUNT(*)>0,'DROP INDEX `idx_retention_created_at`, ',''),
                'ADD INDEX `idx_retention_created_at` (`created_at`), ALGORITHM=INPLACE, LOCK=NONE')
  END FROM information_schema.statistics
  WHERE table_schema=DATABASE() AND table_name='player_gacha_record' AND index_name='idx_retention_created_at'
);
PREPARE retention_stmt FROM @retention_ddl;
EXECUTE retention_stmt;
DEALLOCATE PREPARE retention_stmt;

SET @retention_ddl = (
  SELECT CASE
    WHEN COUNT(*)=1 AND MAX(column_name)='purchased_at' AND MAX(non_unique)=1 THEN 'SELECT 1'
    ELSE CONCAT('ALTER TABLE `player_shop_purchase_record` ', IF(COUNT(*)>0,'DROP INDEX `idx_retention_purchased_at`, ',''),
                'ADD INDEX `idx_retention_purchased_at` (`purchased_at`), ALGORITHM=INPLACE, LOCK=NONE')
  END FROM information_schema.statistics
  WHERE table_schema=DATABASE() AND table_name='player_shop_purchase_record' AND index_name='idx_retention_purchased_at'
);
PREPARE retention_stmt FROM @retention_ddl;
EXECUTE retention_stmt;
DEALLOCATE PREPARE retention_stmt;

SET @retention_ddl = (
  SELECT CASE
    WHEN COUNT(*)=1 AND MAX(column_name)='settled_at' AND MAX(non_unique)=1 THEN 'SELECT 1'
    ELSE CONCAT('ALTER TABLE `player_battle` ', IF(COUNT(*)>0,'DROP INDEX `idx_retention_settled_at`, ',''),
                'ADD INDEX `idx_retention_settled_at` (`settled_at`), ALGORITHM=INPLACE, LOCK=NONE')
  END FROM information_schema.statistics
  WHERE table_schema=DATABASE() AND table_name='player_battle' AND index_name='idx_retention_settled_at'
);
PREPARE retention_stmt FROM @retention_ddl;
EXECUTE retention_stmt;
DEALLOCATE PREPARE retention_stmt;

SET @retention_ddl = (
  SELECT CASE
    WHEN COUNT(*)=1 AND MAX(column_name)='started_at' AND MAX(non_unique)=1 THEN 'SELECT 1'
    ELSE CONCAT('ALTER TABLE `player_battle` ', IF(COUNT(*)>0,'DROP INDEX `idx_retention_started_at`, ',''),
                'ADD INDEX `idx_retention_started_at` (`started_at`), ALGORITHM=INPLACE, LOCK=NONE')
  END FROM information_schema.statistics
  WHERE table_schema=DATABASE() AND table_name='player_battle' AND index_name='idx_retention_started_at'
);
PREPARE retention_stmt FROM @retention_ddl;
EXECUTE retention_stmt;
DEALLOCATE PREPARE retention_stmt;

SET @retention_ddl = (
  SELECT CASE
    WHEN COUNT(*)=1 AND MAX(column_name)='createTime' AND MAX(non_unique)=1 THEN 'SELECT 1'
    ELSE CONCAT('ALTER TABLE `player` ', IF(COUNT(*)>0,'DROP INDEX `idx_retention_createTime`, ',''),
                'ADD INDEX `idx_retention_createTime` (`createTime`), ALGORITHM=INPLACE, LOCK=NONE')
  END FROM information_schema.statistics
  WHERE table_schema=DATABASE() AND table_name='player' AND index_name='idx_retention_createTime'
);
PREPARE retention_stmt FROM @retention_ddl;
EXECUTE retention_stmt;
DEALLOCATE PREPARE retention_stmt;

SET @retention_ddl = (
  SELECT CASE
    WHEN COUNT(*)=1 AND MAX(column_name)='created_at' AND MAX(non_unique)=1 THEN 'SELECT 1'
    ELSE CONCAT('ALTER TABLE `player_sign_in_record` ', IF(COUNT(*)>0,'DROP INDEX `idx_retention_created_at`, ',''),
                'ADD INDEX `idx_retention_created_at` (`created_at`), ALGORITHM=INPLACE, LOCK=NONE')
  END FROM information_schema.statistics
  WHERE table_schema=DATABASE() AND table_name='player_sign_in_record' AND index_name='idx_retention_created_at'
);
PREPARE retention_stmt FROM @retention_ddl;
EXECUTE retention_stmt;
DEALLOCATE PREPARE retention_stmt;

SET @retention_ddl = (
  SELECT CASE
    WHEN COUNT(*)=1 AND MAX(column_name)='claimed_at' AND MAX(non_unique)=1 THEN 'SELECT 1'
    ELSE CONCAT('ALTER TABLE `player_task_reward_claim` ', IF(COUNT(*)>0,'DROP INDEX `idx_retention_claimed_at`, ',''),
                'ADD INDEX `idx_retention_claimed_at` (`claimed_at`), ALGORITHM=INPLACE, LOCK=NONE')
  END FROM information_schema.statistics
  WHERE table_schema=DATABASE() AND table_name='player_task_reward_claim' AND index_name='idx_retention_claimed_at'
);
PREPARE retention_stmt FROM @retention_ddl;
EXECUTE retention_stmt;
DEALLOCATE PREPARE retention_stmt;

SET @retention_ddl = (
  SELECT CASE
    WHEN COUNT(*)=1 AND MAX(column_name)='claimed_at' AND MAX(non_unique)=1 THEN 'SELECT 1'
    ELSE CONCAT('ALTER TABLE `player_activity_point_reward_claim` ', IF(COUNT(*)>0,'DROP INDEX `idx_retention_claimed_at`, ',''),
                'ADD INDEX `idx_retention_claimed_at` (`claimed_at`), ALGORITHM=INPLACE, LOCK=NONE')
  END FROM information_schema.statistics
  WHERE table_schema=DATABASE() AND table_name='player_activity_point_reward_claim' AND index_name='idx_retention_claimed_at'
);
PREPARE retention_stmt FROM @retention_ddl;
EXECUTE retention_stmt;
DEALLOCATE PREPARE retention_stmt;

SET @retention_ddl = (
  SELECT CASE
    WHEN COUNT(*)=1 AND MAX(column_name)='claimTime' AND MAX(non_unique)=1 THEN 'SELECT 1'
    ELSE CONCAT('ALTER TABLE `mailmessage` ', IF(COUNT(*)>0,'DROP INDEX `idx_retention_claimTime`, ',''),
                'ADD INDEX `idx_retention_claimTime` (`claimTime`), ALGORITHM=INPLACE, LOCK=NONE')
  END FROM information_schema.statistics
  WHERE table_schema=DATABASE() AND table_name='mailmessage' AND index_name='idx_retention_claimTime'
);
PREPARE retention_stmt FROM @retention_ddl;
EXECUTE retention_stmt;
DEALLOCATE PREPARE retention_stmt;
