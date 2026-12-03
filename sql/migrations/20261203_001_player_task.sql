-- Task progress and successful reward claims for existing game databases.
CREATE TABLE IF NOT EXISTS `player_task_progress` (
  `player_id` bigint NOT NULL COMMENT '角色ID',
  `task_category` tinyint unsigned NOT NULL COMMENT '1主线，2成就，3每日，4每周，5七日',
  `period_id` bigint unsigned NOT NULL COMMENT '主线和成就为0，日周任务为周期起点Unix秒，七日为Activity.ID',
  `task_id` int NOT NULL COMMENT 'Task.ID',
  `progress` bigint unsigned NOT NULL DEFAULT 0 COMMENT '当前进度',
  `completed_at` datetime(6) NULL COMMENT '首次达标时间（UTC）',
  `updated_at` datetime(6) NOT NULL COMMENT '进度更新时间（UTC）',
  PRIMARY KEY (`player_id`,`task_category`,`period_id`,`task_id`)
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COMMENT='角色任务进度';

CREATE TABLE IF NOT EXISTS `player_task_reward_claim` (
  `player_id` bigint NOT NULL COMMENT '角色ID',
  `task_category` tinyint unsigned NOT NULL COMMENT '1主线，2成就，3每日，4每周，5七日',
  `period_id` bigint unsigned NOT NULL COMMENT '与任务进度使用相同的周期规则',
  `reward_kind` tinyint unsigned NOT NULL COMMENT '1任务奖励，2旧版积分宝箱记录',
  `target_id` int NOT NULL COMMENT '新任务奖励对应Task.ID，旧版积分宝箱对应SevenIntegral.ID',
  `reward_snapshot_json` longtext NOT NULL COMMENT '实际发放奖励快照，包含道具ID和发放数量',
  `operation_id` char(32) CHARACTER SET ascii COLLATE ascii_bin NULL COMMENT '可选的领取请求幂等ID',
  `claimed_at` datetime(6) NOT NULL COMMENT '领取成功时间（UTC）',
  PRIMARY KEY (`player_id`,`task_category`,`period_id`,`reward_kind`,`target_id`),
  UNIQUE KEY `uk_player_task_claim_operation` (`player_id`,`operation_id`)
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COMMENT='角色任务和活动奖励领取记录';
