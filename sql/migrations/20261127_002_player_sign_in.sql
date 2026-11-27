-- Sign-in history and permanent milestone claims for existing game databases.
-- Safe to run repeatedly. No existing player data is replaced.
CREATE TABLE IF NOT EXISTS `player_sign_in_record` (
  `player_id` bigint(20) NOT NULL COMMENT '玩家ID',
  `sign_date` date NOT NULL COMMENT '签到日期；补签时为被补签日期',
  `month_key` char(6) CHARACTER SET ascii COLLATE ascii_bin NOT NULL COMMENT '签到所属月份YYYYMM',
  `is_makeup` tinyint(1) NOT NULL DEFAULT '0' COMMENT '是否补签',
  `counts_toward_lifetime` tinyint(1) NOT NULL DEFAULT '1' COMMENT '是否计入永久累计签到',
  `monthly_reward_claimed` tinyint(1) NOT NULL DEFAULT '0' COMMENT '本次月度签到奖励是否领取',
  `signed_at` datetime(6) NOT NULL COMMENT '签到写入时间（UTC）',
  PRIMARY KEY (`player_id`,`sign_date`),
  KEY `idx_player_sign_in_month` (`player_id`,`month_key`,`sign_date`),
  KEY `idx_player_sign_in_lifetime` (`player_id`,`counts_toward_lifetime`,`sign_date`)
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COMMENT='玩家每日签到记录';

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
