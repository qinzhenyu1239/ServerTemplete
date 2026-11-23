CREATE TABLE IF NOT EXISTS `player_chapter_sweep_operation` (
  `id` bigint NOT NULL,
  `player_id` bigint NOT NULL,
  `operation_id` char(32) CHARACTER SET ascii COLLATE ascii_bin NOT NULL,
  `stage_id` int NOT NULL,
  `request_hash` char(64) CHARACTER SET ascii COLLATE ascii_bin NOT NULL,
  `result_status` int NOT NULL DEFAULT -1,
  `response_json` longtext NOT NULL,
  `created_at` datetime(6) NOT NULL,
  `completed_at` datetime(6) NOT NULL,
  `expires_at` datetime(6) NOT NULL,
  PRIMARY KEY (`id`),
  UNIQUE KEY `uk_chapter_sweep_operation` (`player_id`,`operation_id`),
  KEY `idx_chapter_sweep_expire` (`expires_at`)
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COMMENT='章节扫荡幂等操作';
