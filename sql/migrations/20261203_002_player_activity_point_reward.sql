-- Successful activity point reward claims for existing game databases.
CREATE TABLE IF NOT EXISTS `player_activity_point_reward_claim` (
  `player_id` bigint NOT NULL COMMENT '角色ID',
  `activity_type` tinyint unsigned NOT NULL COMMENT '活动类型，1七日活动',
  `activity_period_id` bigint unsigned NOT NULL COMMENT '活动期次ID，按配置行区分期次时使用Activity.ID',
  `reward_id` int NOT NULL COMMENT '该期积分档位配置ID，七日活动对应SevenIntegral.ID',
  `point_item_id` int NOT NULL COMMENT '用于判断积分门槛的道具ID，七日活动对应SevenIntegral.ItemID',
  `required_points` bigint unsigned NOT NULL COMMENT '领取时的积分门槛，七日活动对应SevenIntegral.Integral',
  `reward_snapshot_json` longtext NOT NULL COMMENT '实际发放奖励快照，包含道具ID和发放数量',
  `operation_id` char(32) CHARACTER SET ascii COLLATE ascii_bin NULL COMMENT '可选的领取请求幂等ID',
  `claimed_at` datetime(6) NOT NULL COMMENT '领取成功时间（UTC）',
  PRIMARY KEY (`player_id`,`activity_type`,`activity_period_id`,`reward_id`),
  UNIQUE KEY `uk_player_activity_point_reward_operation` (`player_id`,`operation_id`)
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COMMENT='角色活动积分达标奖励领取记录';
