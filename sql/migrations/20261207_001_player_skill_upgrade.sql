-- 玩家技能等级：技能属性、升级消耗和解锁条件统一读取服务端 SkillUpgrade 配置。
-- 未创建记录的技能按配置初始等级处理；首次查询或升级时由业务层按需初始化。
CREATE TABLE IF NOT EXISTS `player_skill` (
  `player_id` bigint(20) NOT NULL COMMENT '玩家ID',
  `skill_id` int(11) NOT NULL COMMENT 'SkillUpgrade.SkillID',
  `level` smallint(5) unsigned NOT NULL DEFAULT '1' COMMENT '当前技能等级',
  `version` int(10) unsigned NOT NULL DEFAULT '0' COMMENT '并发控制版本号',
  `created_at` datetime(6) NOT NULL DEFAULT CURRENT_TIMESTAMP(6),
  `updated_at` datetime(6) NOT NULL DEFAULT CURRENT_TIMESTAMP(6) ON UPDATE CURRENT_TIMESTAMP(6),
  PRIMARY KEY (`player_id`,`skill_id`),
  CONSTRAINT `fk_player_skill_player`
    FOREIGN KEY (`player_id`) REFERENCES `player` (`id`) ON DELETE CASCADE
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COMMENT='玩家技能等级';

-- 技能升级会扣除 player_item，使用 operation_id 保证客户端重试不会重复扣除和升级。
-- operation_id 由网络层生成并由 SkillManager 内部管理，UI 不接触该字段。
CREATE TABLE IF NOT EXISTS `player_skill_upgrade_operation` (
  `player_id` bigint(20) NOT NULL COMMENT '玩家ID',
  `operation_id` char(32) CHARACTER SET ascii COLLATE ascii_bin NOT NULL COMMENT '幂等操作ID',
  `skill_id` int(11) NOT NULL COMMENT '升级的技能ID',
  `expected_level` smallint(5) unsigned NOT NULL COMMENT '请求发起时的技能等级',
  `previous_level` smallint(5) unsigned NOT NULL DEFAULT '0' COMMENT '升级前实际等级',
  `current_level` smallint(5) unsigned NOT NULL DEFAULT '0' COMMENT '升级后实际等级',
  `request_hash` char(64) CHARACTER SET ascii COLLATE ascii_bin NOT NULL COMMENT '规范化请求内容的SHA-256',
  `result_status` int(11) NOT NULL DEFAULT '-1' COMMENT '-1处理中，其他为业务结果码',
  `cost_snapshot_json` longtext NULL COMMENT '服务端实际扣除的材料快照',
  `response_json` longtext NOT NULL COMMENT '首次执行的完整响应快照',
  `created_at` datetime(6) NOT NULL,
  `completed_at` datetime(6) NULL,
  `expires_at` datetime(6) NOT NULL,
  PRIMARY KEY (`player_id`,`operation_id`),
  KEY `idx_skill_upgrade_operation_expiry` (`expires_at`),
  CONSTRAINT `fk_skill_upgrade_operation_player`
    FOREIGN KEY (`player_id`) REFERENCES `player` (`id`) ON DELETE CASCADE
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COMMENT='技能升级经济操作幂等记录';
