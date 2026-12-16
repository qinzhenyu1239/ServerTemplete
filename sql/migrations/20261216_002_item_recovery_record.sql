CREATE TABLE IF NOT EXISTS `player_item_recovery_record` (
  `id` bigint NOT NULL AUTO_INCREMENT,
  `player_id` bigint NOT NULL COMMENT '玩家ID',
  `recovery_type` tinyint NOT NULL COMMENT '1自然恢复 2每日补充 3每日清零 4每周清零 5每月清零',
  `item_changes_json` longtext NOT NULL COMMENT '同类结算的实际道具变化快照',
  `created_at` datetime(6) NOT NULL COMMENT '实际结算时间 UTC',
  PRIMARY KEY (`id`),
  KEY `idx_recovery_player_time` (`player_id`,`created_at`,`id`)
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COMMENT='道具恢复及周期重置记录';
