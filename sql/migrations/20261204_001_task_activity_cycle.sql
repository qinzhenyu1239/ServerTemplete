-- Apply to the selected game database after the task and activity reward migrations.

DROP TABLE IF EXISTS `player_task_progress_subject`;

SET @task_cycle_ddl = IF(
  EXISTS(SELECT 1 FROM information_schema.COLUMNS
    WHERE TABLE_SCHEMA=DATABASE() AND TABLE_NAME='player_task_progress' AND COLUMN_NAME='cycle_start_at'),
  'SELECT 1',
  'ALTER TABLE `player_task_progress` ADD COLUMN `cycle_start_at` bigint unsigned NOT NULL DEFAULT 0 COMMENT ''刷新周期起点Unix秒，固定期次为0，每日为北京时间当天零点，每周为北京时间周一零点'' AFTER `period_id`');
PREPARE task_cycle_stmt FROM @task_cycle_ddl;
EXECUTE task_cycle_stmt;
DEALLOCATE PREPARE task_cycle_stmt;

SET @task_cycle_ddl = IF(
  (SELECT GROUP_CONCAT(COLUMN_NAME ORDER BY SEQ_IN_INDEX SEPARATOR ',')
    FROM information_schema.STATISTICS
    WHERE TABLE_SCHEMA=DATABASE() AND TABLE_NAME='player_task_progress' AND INDEX_NAME='PRIMARY') = 'player_id,task_category,period_id,cycle_start_at,task_id',
  'SELECT 1',
  'ALTER TABLE `player_task_progress` DROP PRIMARY KEY, ADD PRIMARY KEY (`player_id`,`task_category`,`period_id`,`cycle_start_at`,`task_id`)');
PREPARE task_cycle_stmt FROM @task_cycle_ddl;
EXECUTE task_cycle_stmt;
DEALLOCATE PREPARE task_cycle_stmt;

SET @task_cycle_ddl = IF(
  EXISTS(SELECT 1 FROM information_schema.COLUMNS
    WHERE TABLE_SCHEMA=DATABASE() AND TABLE_NAME='player_task_reward_claim' AND COLUMN_NAME='cycle_start_at'),
  'SELECT 1',
  'ALTER TABLE `player_task_reward_claim` ADD COLUMN `cycle_start_at` bigint unsigned NOT NULL DEFAULT 0 COMMENT ''刷新周期起点Unix秒，固定期次为0，每日为北京时间当天零点，每周为北京时间周一零点'' AFTER `period_id`');
PREPARE task_cycle_stmt FROM @task_cycle_ddl;
EXECUTE task_cycle_stmt;
DEALLOCATE PREPARE task_cycle_stmt;

SET @task_cycle_ddl = IF(
  (SELECT GROUP_CONCAT(COLUMN_NAME ORDER BY SEQ_IN_INDEX SEPARATOR ',')
    FROM information_schema.STATISTICS
    WHERE TABLE_SCHEMA=DATABASE() AND TABLE_NAME='player_task_reward_claim' AND INDEX_NAME='PRIMARY') = 'player_id,task_category,period_id,cycle_start_at,reward_kind,target_id',
  'SELECT 1',
  'ALTER TABLE `player_task_reward_claim` DROP PRIMARY KEY, ADD PRIMARY KEY (`player_id`,`task_category`,`period_id`,`cycle_start_at`,`reward_kind`,`target_id`)');
PREPARE task_cycle_stmt FROM @task_cycle_ddl;
EXECUTE task_cycle_stmt;
DEALLOCATE PREPARE task_cycle_stmt;

SET @task_cycle_ddl = IF(
  EXISTS(SELECT 1 FROM information_schema.COLUMNS
    WHERE TABLE_SCHEMA=DATABASE() AND TABLE_NAME='player_activity_point_reward_claim' AND COLUMN_NAME='cycle_start_at'),
  'SELECT 1',
  'ALTER TABLE `player_activity_point_reward_claim` ADD COLUMN `cycle_start_at` bigint unsigned NOT NULL DEFAULT 0 COMMENT ''刷新周期起点Unix秒，固定期次为0，每日为北京时间当天零点，每周为北京时间周一零点'' AFTER `activity_period_id`');
PREPARE task_cycle_stmt FROM @task_cycle_ddl;
EXECUTE task_cycle_stmt;
DEALLOCATE PREPARE task_cycle_stmt;

SET @task_cycle_ddl = IF(
  (SELECT GROUP_CONCAT(COLUMN_NAME ORDER BY SEQ_IN_INDEX SEPARATOR ',')
    FROM information_schema.STATISTICS
    WHERE TABLE_SCHEMA=DATABASE() AND TABLE_NAME='player_activity_point_reward_claim' AND INDEX_NAME='PRIMARY') = 'player_id,activity_type,activity_period_id,cycle_start_at,reward_id',
  'SELECT 1',
  'ALTER TABLE `player_activity_point_reward_claim` DROP PRIMARY KEY, ADD PRIMARY KEY (`player_id`,`activity_type`,`activity_period_id`,`cycle_start_at`,`reward_id`)');
PREPARE task_cycle_stmt FROM @task_cycle_ddl;
EXECUTE task_cycle_stmt;
DEALLOCATE PREPARE task_cycle_stmt;

ALTER TABLE `player_task_progress` MODIFY COLUMN `task_category` tinyint unsigned NOT NULL COMMENT '1主线，2成就，3每日，4每周，5活动',
  MODIFY COLUMN `period_id` bigint unsigned NOT NULL COMMENT '主线和成就为0，日周任务为周期起点Unix秒，活动为Activity.ID';
ALTER TABLE `player_task_reward_claim` MODIFY COLUMN `task_category` tinyint unsigned NOT NULL COMMENT '1主线，2成就，3每日，4每周，5活动';
