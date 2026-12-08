-- 只保存已解锁的陷阱，解锁时从 1 级开始。
CREATE TABLE IF NOT EXISTS `player_trap` (
  `player_id` bigint(20) NOT NULL COMMENT '玩家ID',
  `trap_id` int(11) NOT NULL COMMENT 'Trap.TrapID',
  `level` smallint(5) unsigned NOT NULL DEFAULT '1' COMMENT '当前陷阱等级',
  `unlocked_at` datetime(6) NOT NULL DEFAULT CURRENT_TIMESTAMP(6) COMMENT '首次解锁时间',
  `updated_at` datetime(6) NOT NULL DEFAULT CURRENT_TIMESTAMP(6) ON UPDATE CURRENT_TIMESTAMP(6),
  PRIMARY KEY (`player_id`,`trap_id`),
  CONSTRAINT `fk_player_trap_player`
    FOREIGN KEY (`player_id`) REFERENCES `player` (`id`) ON DELETE CASCADE
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COMMENT='玩家陷阱解锁和等级';

-- 操作记录与材料扣除、陷阱等级更新在同一事务提交。
CREATE TABLE IF NOT EXISTS `player_trap_operation` (
  `player_id` bigint(20) NOT NULL COMMENT '玩家ID',
  `operation_id` char(32) CHARACTER SET ascii COLLATE ascii_bin NOT NULL COMMENT '幂等操作ID',
  `trap_id` int(11) NOT NULL COMMENT 'Trap.TrapID',
  `operation_type` tinyint unsigned NOT NULL COMMENT '1解锁，2升级',
  `expected_level` smallint(5) unsigned NOT NULL COMMENT '请求发起时的陷阱等级，0表示未解锁',
  `request_hash` char(64) CHARACTER SET ascii COLLATE ascii_bin NOT NULL COMMENT '规范化请求内容的SHA-256',
  `result_status` int(11) NOT NULL DEFAULT '-1' COMMENT '-1处理中，其他为业务结果码',
  `cost_snapshot_json` longtext NULL COMMENT '服务端实际扣除的材料快照',
  `response_json` longtext NOT NULL COMMENT '首次执行的完整响应快照',
  `created_at` datetime(6) NOT NULL,
  `completed_at` datetime(6) NULL,
  `expires_at` datetime(6) NOT NULL,
  PRIMARY KEY (`player_id`,`operation_id`),
  KEY `idx_trap_operation_expiry` (`expires_at`),
  CONSTRAINT `fk_player_trap_operation_player`
    FOREIGN KEY (`player_id`) REFERENCES `player` (`id`) ON DELETE CASCADE
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COMMENT='陷阱解锁和升级操作幂等记录';

