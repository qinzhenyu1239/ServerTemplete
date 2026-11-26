CREATE TABLE IF NOT EXISTS `player_equipment_decompose_operation` (
  `player_id` bigint(20) NOT NULL COMMENT '玩家ID',
  `operation_id` varchar(64) NOT NULL COMMENT '客户端幂等操作ID',
  `item_id` int(11) NOT NULL COMMENT '分解的Item配置表ID',
  `result_status` int(11) NOT NULL DEFAULT '-1' COMMENT '-1处理中，其他为领域结果',
  `response_json` text NOT NULL COMMENT '幂等响应快照',
  `created_at` datetime(6) NOT NULL,
  `completed_at` datetime(6) NULL,
  `expires_at` datetime(6) NOT NULL,
  PRIMARY KEY (`player_id`,`operation_id`),
  KEY `idx_player_equipment_decompose_expiry` (`expires_at`),
  CONSTRAINT `fk_player_equipment_decompose_player`
    FOREIGN KEY (`player_id`) REFERENCES `player` (`id`) ON DELETE CASCADE
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COMMENT='装备分解幂等操作';
