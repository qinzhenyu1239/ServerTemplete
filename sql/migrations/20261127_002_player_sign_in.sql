-- Sign-in history and permanent milestone claims for existing game databases.
-- Safe to run repeatedly. No existing player data is replaced.
CREATE TABLE IF NOT EXISTS `player_sign_in_record` (
  `id` bigint NOT NULL AUTO_INCREMENT COMMENT '签到或里程碑记录ID',
  `player_id` bigint NOT NULL COMMENT '玩家ID',
  `record_type` tinyint unsigned NOT NULL COMMENT '1实际签到，2里程碑奖励记录',
  `sign_date` date DEFAULT NULL COMMENT '实际签到对应日期，里程碑记录为空',
  `month_key` char(6) CHARACTER SET ascii COLLATE ascii_bin DEFAULT NULL COMMENT '签到月份YYYYMM，仅实际签到记录使用',
  `is_makeup` tinyint(1) NOT NULL DEFAULT '0' COMMENT '是否补签，仅实际签到记录使用',
  `counts_toward_lifetime` tinyint(1) NOT NULL DEFAULT '1' COMMENT '是否计入永久累计签到，仅实际签到记录使用',
  `monthly_reward_claimed` tinyint(1) NOT NULL DEFAULT '0' COMMENT '本次月度签到奖励是否领取，仅实际签到记录使用',
  `period_type` tinyint unsigned DEFAULT NULL COMMENT '里程碑周期：1周，2月，3永久累计',
  `period_key` varchar(16) CHARACTER SET ascii COLLATE ascii_bin DEFAULT NULL COMMENT '周如2026W48，月如202611，永久累计固定为LIFETIME',
  `milestone_id` int DEFAULT NULL COMMENT '里程碑奖励配置ID',
  `required_sign_count` int unsigned DEFAULT NULL COMMENT '解锁该里程碑所需签到次数',
  `claim_status` tinyint unsigned DEFAULT NULL COMMENT '里程碑领取状态：0待领取，1已领取',
  `reward_snapshot_json` longtext COMMENT '里程碑解锁时的奖励快照',
  `created_at` datetime(6) NOT NULL COMMENT '记录创建时间（UTC）',
  `claimed_at` datetime(6) DEFAULT NULL COMMENT '里程碑奖励领取时间（UTC）',
  PRIMARY KEY (`id`),
  UNIQUE KEY `uk_player_sign_in_date` (`player_id`,`record_type`,`sign_date`),
  UNIQUE KEY `uk_player_sign_in_milestone` (`player_id`,`record_type`,`period_type`,`period_key`,`milestone_id`),
  KEY `idx_player_sign_in_month` (`player_id`,`record_type`,`month_key`,`sign_date`),
  KEY `idx_player_sign_in_lifetime` (`player_id`,`record_type`,`counts_toward_lifetime`,`sign_date`)
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COMMENT='玩家签到及里程碑奖励记录';

CREATE TABLE IF NOT EXISTS `player_sign_in_milestone_claim` (
  `player_id` bigint(20) NOT NULL COMMENT '玩家ID',
  `milestone_id` int(11) NOT NULL COMMENT '永久累计签到奖励配置ID',
  `milestone_days` int(11) unsigned NOT NULL COMMENT '解锁所需永久累计签到天数',
  `claim_status` tinyint(3) unsigned NOT NULL DEFAULT '0' COMMENT '领取状态：0待领取，1已领取',
  `reward_snapshot_json` longtext NOT NULL COMMENT '解锁时的奖励快照',
  `unlocked_at` datetime(6) NOT NULL COMMENT '达到累计签到条件的时间（UTC）',
  `claimed_at` datetime(6) NULL COMMENT '奖励领取时间（UTC）',
  PRIMARY KEY (`player_id`,`milestone_id`),
  UNIQUE KEY `uk_player_sign_in_milestone_days` (`player_id`,`milestone_days`)
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COMMENT='玩家永久累计签到里程碑奖励领取状态';

CREATE TABLE IF NOT EXISTS `player_sign_in_operation` (
  `id` bigint(20) NOT NULL COMMENT '操作记录ID',
  `player_id` bigint(20) NOT NULL COMMENT '玩家ID',
  `operation_id` char(32) CHARACTER SET ascii COLLATE ascii_bin NOT NULL COMMENT '客户端幂等操作ID',
  `operation_type` tinyint(3) unsigned NOT NULL COMMENT '操作类型：1补签，2领取累计奖励',
  `target_value` varchar(32) CHARACTER SET ascii COLLATE ascii_bin NOT NULL COMMENT '补签日期或累计奖励配置ID',
  `request_hash` char(64) CHARACTER SET ascii COLLATE ascii_bin NOT NULL COMMENT '规范化请求摘要',
  `result_status` int(11) NOT NULL DEFAULT '-1' COMMENT '领域结果状态',
  `response_json` longtext NOT NULL COMMENT '幂等响应快照',
  `created_at` datetime(6) NOT NULL COMMENT '创建时间（UTC）',
  `completed_at` datetime(6) NULL COMMENT '完成时间（UTC）',
  PRIMARY KEY (`id`),
  UNIQUE KEY `uk_player_sign_in_operation` (`player_id`,`operation_id`)
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COMMENT='玩家签到经济操作幂等记录';
