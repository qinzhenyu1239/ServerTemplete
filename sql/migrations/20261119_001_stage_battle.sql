CREATE TABLE IF NOT EXISTS `player_chapter_progress` (
  `player_id` bigint NOT NULL,
  `stage_id` int NOT NULL,
  `highest_wave` smallint unsigned NOT NULL DEFAULT 0,
  `cleared_at` datetime(6) NULL,
  `updated_at` datetime(6) NOT NULL DEFAULT CURRENT_TIMESTAMP(6) ON UPDATE CURRENT_TIMESTAMP(6),
  PRIMARY KEY (`player_id`,`stage_id`)
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COMMENT='玩家章节进度';

CREATE TABLE IF NOT EXISTS `player_stage_battle` (
  `battle_id` bigint NOT NULL,
  `player_id` bigint NOT NULL,
  `stage_id` int NOT NULL,
  `status` tinyint unsigned NOT NULL DEFAULT 0,
  `battle_result` tinyint unsigned NOT NULL DEFAULT 0,
  `highest_wave` smallint unsigned NOT NULL DEFAULT 0,
  `stamina_item_id` int NOT NULL DEFAULT 10027,
  `stamina_cost` int unsigned NOT NULL DEFAULT 0,
  `reward_json` longtext NULL,
  `started_at` datetime(6) NOT NULL DEFAULT CURRENT_TIMESTAMP(6),
  `settled_at` datetime(6) NULL,
  `expires_at` datetime(6) NOT NULL,
  PRIMARY KEY (`battle_id`),
  KEY `idx_stage_battle_player` (`player_id`,`started_at`),
  KEY `idx_stage_battle_expire` (`status`,`expires_at`)
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COMMENT='玩家关卡战斗记录';

CREATE TABLE IF NOT EXISTS `player_stage_battle_operation` (
  `id` bigint NOT NULL,
  `player_id` bigint NOT NULL,
  `operation_id` char(32) CHARACTER SET ascii COLLATE ascii_bin NOT NULL,
  `operation_type` tinyint unsigned NOT NULL,
  `battle_id` bigint NOT NULL DEFAULT 0,
  `request_hash` char(64) CHARACTER SET ascii COLLATE ascii_bin NOT NULL,
  `result_status` int NOT NULL DEFAULT -1,
  `response_json` longtext NOT NULL,
  `created_at` datetime(6) NOT NULL,
  `completed_at` datetime(6) NOT NULL,
  `expires_at` datetime(6) NOT NULL,
  PRIMARY KEY (`id`),
  UNIQUE KEY `uk_stage_battle_operation` (`player_id`,`operation_id`),
  KEY `idx_stage_battle_operation_battle` (`battle_id`),
  KEY `idx_stage_battle_operation_expire` (`expires_at`)
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COMMENT='关卡战斗请求幂等操作';
