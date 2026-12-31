-- --------------------------------------------------------
-- 主机:                           127.0.0.1
-- 服务器版本:                        5.7.15-log - MySQL Community Server (GPL)
-- 服务器操作系统:                      Win64
-- HeidiSQL 版本:                  9.4.0.5138
-- --------------------------------------------------------

/*!40101 SET @OLD_CHARACTER_SET_CLIENT=@@CHARACTER_SET_CLIENT */;
/*!40101 SET NAMES utf8 */;
/*!50503 SET NAMES utf8mb4 */;
/*!40014 SET @OLD_FOREIGN_KEY_CHECKS=@@FOREIGN_KEY_CHECKS, FOREIGN_KEY_CHECKS=0 */;
/*!40101 SET @OLD_SQL_MODE=@@SQL_MODE, SQL_MODE='NO_AUTO_VALUE_ON_ZERO' */;


-- 新建和升级均执行本文件即可，已包含各版本增量变更。升级期间请停止旧版游戏服写入。
-- 导出 zombie_auth 的数据库结构
CREATE DATABASE IF NOT EXISTS `zombie_auth` /*!40100 DEFAULT CHARACTER SET utf8 */;
USE `zombie_auth`;

-- 导出  表 zombie_auth.account 结构
CREATE TABLE IF NOT EXISTS `account` (
  `uid` bigint(20) unsigned NOT NULL COMMENT '玩家唯一的UID号',
  `unick` varchar(32) NOT NULL DEFAULT '""' COMMENT '玩家的昵称',
  `usex` int(8) NOT NULL DEFAULT '0' COMMENT '0:男, 1:女的',
  `uface` int(8) NOT NULL DEFAULT '0' COMMENT '系统默认图像，自定义图像后面再加上',
  `uname` varchar(32) DEFAULT '""' COMMENT '玩家的账号名称',
  `upwd` varchar(32) DEFAULT '""' COMMENT '玩家密码的MD5值',
  `phone` varchar(16) DEFAULT '""' COMMENT '玩家的电话',
  `guest_key` varchar(64) NOT NULL DEFAULT '0' COMMENT '游客账号的唯一的key',
  `email` varchar(64) DEFAULT '""' COMMENT '玩家的email',
  `address` varchar(128) DEFAULT '""' COMMENT '玩家的地址',
  `uvip` int(8) unsigned zerofill NOT NULL DEFAULT '00000000' COMMENT '玩家VIP的等级，这个是最普通的',
  `vip_end_time` int(32) unsigned zerofill NOT NULL DEFAULT '00000000000000000000000000000000' COMMENT '玩家VIP到期的时间撮',
  `is_guest` int(8) unsigned NOT NULL DEFAULT '0' COMMENT '标志改账号是否为游客账号',
  `status` int(8) unsigned zerofill NOT NULL DEFAULT '00000000' COMMENT '0正常，其他的根据需求来定',
  `uchannel` int(8) NOT NULL DEFAULT '0' COMMENT '玩家注册对应的渠道，微信，抖音等',
  `refresh_token_hash` CHAR(64) CHARACTER SET ascii COLLATE ascii_bin NULL DEFAULT NULL COMMENT '免登录凭据的 SHA-256 摘要',
  `refresh_token_expire_at` DATETIME NULL DEFAULT NULL COMMENT '免登录凭据到期时间（UTC）',
  `cancelled_at` DATETIME NULL DEFAULT NULL COMMENT '账号注销时间（UTC），注销时 status=2',
  PRIMARY KEY (`uid`),
  UNIQUE KEY `uk_account_uname` (`uname`)
) ENGINE=InnoDB DEFAULT CHARSET=utf8 ROW_FORMAT=DYNAMIC COMMENT='存放我们的玩家信息';

-- 账号免登录凭据，每个账号仅保留最近一次登录的凭据摘要。
SET @refresh_ddl = (SELECT CASE
  WHEN COUNT(*) = 0 THEN 'ALTER TABLE `account` ADD COLUMN refresh_token_hash CHAR(64) CHARACTER SET ascii COLLATE ascii_bin NULL DEFAULT NULL COMMENT ''免登录凭据的 SHA-256 摘要'' AFTER uchannel'
  WHEN MAX(data_type = 'char' AND character_maximum_length = 64 AND collation_name = 'ascii_bin' AND is_nullable = 'YES' AND column_default IS NULL) = 1 THEN 'SELECT 1'
  ELSE 'ALTER TABLE `account` MODIFY COLUMN refresh_token_hash CHAR(64) CHARACTER SET ascii COLLATE ascii_bin NULL DEFAULT NULL COMMENT ''免登录凭据的 SHA-256 摘要'' AFTER uchannel'
  END FROM information_schema.columns WHERE table_schema = DATABASE() AND table_name = 'account' AND column_name = 'refresh_token_hash');
PREPARE refresh_stmt FROM @refresh_ddl;
EXECUTE refresh_stmt;
DEALLOCATE PREPARE refresh_stmt;

SET @refresh_ddl = (SELECT CASE
  WHEN COUNT(*) = 0 THEN 'ALTER TABLE `account` ADD COLUMN refresh_token_expire_at DATETIME NULL DEFAULT NULL COMMENT ''免登录凭据到期时间（UTC）'' AFTER refresh_token_hash'
  WHEN MAX(data_type = 'datetime' AND datetime_precision = 0 AND is_nullable = 'YES' AND column_default IS NULL) = 1 THEN 'SELECT 1'
  ELSE 'ALTER TABLE `account` MODIFY COLUMN refresh_token_expire_at DATETIME NULL DEFAULT NULL COMMENT ''免登录凭据到期时间（UTC）'' AFTER refresh_token_hash'
  END FROM information_schema.columns WHERE table_schema = DATABASE() AND table_name = 'account' AND column_name = 'refresh_token_expire_at');
PREPARE refresh_stmt FROM @refresh_ddl;
EXECUTE refresh_stmt;
DEALLOCATE PREPARE refresh_stmt;

-- 逻辑注销保留原账号名及唯一索引。正常、冻结账号的注销时间为空。
SET @cancel_ddl = (SELECT CASE
  WHEN COUNT(*) = 0 THEN 'ALTER TABLE `account` ADD COLUMN cancelled_at DATETIME NULL DEFAULT NULL COMMENT ''账号注销时间（UTC），注销时 status=2'' AFTER refresh_token_expire_at'
  WHEN MAX(data_type = 'datetime' AND datetime_precision = 0 AND is_nullable = 'YES' AND column_default IS NULL
    AND extra = '' AND column_comment = '账号注销时间（UTC），注销时 status=2') = 1 THEN 'SELECT 1'
  ELSE 'ALTER TABLE `account` MODIFY COLUMN cancelled_at DATETIME NULL DEFAULT NULL COMMENT ''账号注销时间（UTC），注销时 status=2'' AFTER refresh_token_expire_at'
  END FROM information_schema.columns WHERE table_schema = DATABASE() AND table_name = 'account' AND column_name = 'cancelled_at');
PREPARE cancel_stmt FROM @cancel_ddl;
EXECUTE cancel_stmt;
DEALLOCATE PREPARE cancel_stmt;

-- 导出 zombie_game 的数据库结构
CREATE DATABASE IF NOT EXISTS `zombie_game` /*!40100 DEFAULT CHARACTER SET utf8 */;
USE `zombie_game`;

CREATE TABLE IF NOT EXISTS `server_status` (
  `server_id` int NOT NULL COMMENT '服务器ID，对应HttpServerZone.ID',
  `operation_status` tinyint NOT NULL DEFAULT 1 COMMENT '运营状态，1运行，2维护',
  `maintenance_notice` varchar(500) DEFAULT NULL COMMENT '维护公告',
  `maintenance_end_time` datetime DEFAULT NULL COMMENT '预计维护结束时间（UTC）',
  `update_time` datetime NOT NULL DEFAULT CURRENT_TIMESTAMP ON UPDATE CURRENT_TIMESTAMP COMMENT '最后更新时间',
  PRIMARY KEY (`server_id`)
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COMMENT='服务器运营状态';

UPDATE server_status SET operation_status = 2 WHERE operation_status = 0;
SET @status_ddl = IF(EXISTS (
  SELECT 1 FROM information_schema.columns
  WHERE table_schema = DATABASE() AND table_name = 'server_status' AND column_name = 'operation_status'
    AND column_default = '1' AND data_type = 'tinyint' AND is_nullable = 'NO'
    AND column_comment = '运营状态，1运行，2维护'),
  'SELECT 1', 'ALTER TABLE server_status MODIFY operation_status tinyint NOT NULL DEFAULT 1 COMMENT ''运营状态，1运行，2维护''');
PREPARE status_stmt FROM @status_ddl;
EXECUTE status_stmt;
DEALLOCATE PREPARE status_stmt;

-- 导出  表 zombie_game.bonues 结构
CREATE TABLE IF NOT EXISTS `bonues` (
  `id` bigint(20) NOT NULL AUTO_INCREMENT COMMENT '领取奖励的唯一ID号',
  `uid` bigint(20) NOT NULL COMMENT '用户的UID',
  `tid` int(11) NOT NULL DEFAULT '0' COMMENT '奖励对应的类型',
  `status` int(11) NOT NULL DEFAULT '0' COMMENT '是否已经领取, 0未领取，1已领取,2已过期',
  `time` int(11) NOT NULL DEFAULT '0' COMMENT '发放奖励的时间戳',
  `endTime` int(11) NOT NULL DEFAULT '0' COMMENT 'endTime: 奖励结束领取的时间;',
  `bonuesDesic` varchar(64) NOT NULL DEFAULT '  ' COMMENT '发生奖励的原因',
  `bonues1` int(11) NOT NULL DEFAULT '0' COMMENT '第1个奖励数据',
  `bonues2` int(11) NOT NULL DEFAULT '0' COMMENT '第2个奖励数据',
  `bonues3` int(11) NOT NULL DEFAULT '0' COMMENT '第3个奖励数据',
  `bonues4` int(11) NOT NULL DEFAULT '0' COMMENT '第4个奖励数据',
  `bonues5` int(11) NOT NULL DEFAULT '0' COMMENT '第5个奖励数据',
  PRIMARY KEY (`id`)
) ENGINE=InnoDB DEFAULT CHARSET=utf8 ROW_FORMAT=DYNAMIC COMMENT='玩家奖励管理';

-- 导出  表 zombie_game.gamegoods 结构
CREATE TABLE IF NOT EXISTS `gamegoods` (
  `id` bigint(20) NOT NULL AUTO_INCREMENT COMMENT '物品实例ID号',
  `uid` bigint(20) NOT NULL COMMENT '用户的UID',
  `tid` int(11) NOT NULL DEFAULT '0' COMMENT '物品的类型ID，关联背包物品的配置表',
  `num` int(11) NOT NULL DEFAULT '0' COMMENT '背包物品的数目',
  `strengData` varbinary(64) DEFAULT '0' COMMENT '可选，不同游戏，可能不一样,保存当前装备的强化数据,可以考虑使用protobuf序列化',
  PRIMARY KEY (`id`)
) ENGINE=InnoDB DEFAULT CHARSET=utf8 ROW_FORMAT=DYNAMIC COMMENT='玩家当前的任务实例列表';

-- 导出  表 zombie_game.loginbonues 结构
CREATE TABLE IF NOT EXISTS `loginbonues` (
  `id` bigint(20) NOT NULL AUTO_INCREMENT COMMENT '领取奖励的唯一ID号',
  `uid` bigint(20) NOT NULL COMMENT '用户的UID',
  `bonues` int(11) NOT NULL DEFAULT '0' COMMENT '奖励的数目',
  `status` int(11) NOT NULL DEFAULT '0' COMMENT '是否已经领取, 0未领取，1已领取',
  `bonues_time` int(11) NOT NULL DEFAULT '0' COMMENT '发放奖励的时间',
  `days` int(11) NOT NULL DEFAULT '0' COMMENT '连续登陆天数',
  PRIMARY KEY (`id`)
) ENGINE=InnoDB DEFAULT CHARSET=utf8 ROW_FORMAT=DYNAMIC COMMENT='登陆奖励管理';

-- 导出  表 zombie_game.mailmessage 结构
CREATE TABLE IF NOT EXISTS `mailmessage` (
  `id` bigint NOT NULL AUTO_INCREMENT COMMENT '邮件唯一ID',
  `fromPlayerId` bigint NOT NULL DEFAULT -1 COMMENT '发件玩家，系统为-1',
  `toPlayerId` bigint NOT NULL COMMENT '收件玩家',
  `msgBody` text NOT NULL COMMENT '发送时正文快照',
  `status` int NOT NULL DEFAULT 0 COMMENT '旧协议兼容列，新业务不使用',
  `sendTime` bigint NOT NULL DEFAULT 0 COMMENT '实际发送Unix秒',
  `userData` bigint NOT NULL DEFAULT 0 COMMENT '旧数据保留列',
  `readTime` bigint NOT NULL DEFAULT 0 COMMENT '0未读，否则首次阅读Unix秒',
  `mailType` tinyint NOT NULL DEFAULT 0 COMMENT '0普通，1资源',
  `title` varchar(128) NOT NULL DEFAULT '' COMMENT '发送时标题快照',
  `sourceType` int NOT NULL DEFAULT 0 COMMENT '来源类型',
  `sourceKey` varchar(128) CHARACTER SET utf8mb4 COLLATE utf8mb4_bin DEFAULT NULL COMMENT '来源去重标识',
  `expireTime` bigint NOT NULL DEFAULT 0 COMMENT '到期Unix秒，0仅兼容旧邮件',
  `claimTime` bigint NOT NULL DEFAULT 0 COMMENT '附件领取Unix秒',
  `claim_snapshot_json` longtext NULL COMMENT '逐次领取的实际奖励、宝石实例与溢出明细',
  `deleteTime` bigint NOT NULL DEFAULT 0 COMMENT '删除Unix秒',
  `deleteReason` tinyint NOT NULL DEFAULT 0 COMMENT '1玩家删除，2到期，3超容量',
  targetType tinyint NOT NULL DEFAULT 1 COMMENT '1个人 2区服 3全服',
  serverId int NOT NULL DEFAULT 0 COMMENT '投递区服',
  registerBefore bigint NOT NULL DEFAULT 0 COMMENT '创建角色截止秒，0不限',
  revokedAt bigint NOT NULL DEFAULT 0 COMMENT '撤回时间',
  operatorName varchar(128) NOT NULL DEFAULT '' COMMENT '发布管理员',
  revokedBy varchar(128) NOT NULL DEFAULT '' COMMENT '撤回管理员',
  requestHash char(64) DEFAULT NULL COMMENT '发布参数摘要',
  operationId char(32) DEFAULT NULL COMMENT '管理操作编号',
  UNIQUE KEY uk_mail_operation(serverId,operationId),
  KEY ix_mail_public(targetType,serverId,revokedAt,expireTime,sendTime),
  KEY ix_mail_admin(sourceType,serverId,id),
  KEY ix_mail_delivery(sourceType,serverId,revokedAt,expireTime,sendTime),
  PRIMARY KEY (`id`),
  KEY `ix_mail_recipient_active` (`toPlayerId`,`deleteTime`,`expireTime`),
  KEY `ix_mail_expiry` (`deleteTime`,`expireTime`),
  KEY `idx_retention_claimTime` (`claimTime`),
  UNIQUE KEY `uk_mail_source` (`toPlayerId`,`sourceType`,`sourceKey`)
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COMMENT='玩家邮件';

CREATE TABLE IF NOT EXISTS `mailattachment` (
  `mailId` bigint NOT NULL COMMENT '邮件ID',
  `sortOrder` int NOT NULL COMMENT '附件展示顺序，从1开始',
  `itemId` int NOT NULL COMMENT '物品配置ID',
  `quantity` bigint NOT NULL COMMENT '奖励数量',
  PRIMARY KEY (`mailId`,`sortOrder`)
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COMMENT='邮件附件快照';

CREATE TABLE IF NOT EXISTS `mail_purged_source` (
  `toPlayerId` bigint NOT NULL,
  `sourceType` int NOT NULL,
  `sourceKey` varchar(128) CHARACTER SET utf8mb4 COLLATE utf8mb4_bin NOT NULL,
  `mailId` bigint NOT NULL,
  `payloadHash` char(64) CHARACTER SET ascii COLLATE ascii_bin NOT NULL,
  PRIMARY KEY (`toPlayerId`,`sourceType`,`sourceKey`)
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COMMENT='已清理邮件的来源去重凭据';

-- 排行榜活动与结算记录
-- activity 同时保存活动实例、周期信息和当前运行状态；实时分数由各业务表保存。
-- rank_settlement 保存活动结束后的最终排名以及奖励邮件发放状态。
CREATE TABLE IF NOT EXISTS `activity` (
  `id` bigint(20) NOT NULL AUTO_INCREMENT COMMENT '活动实例ID',
  `activity_code` varchar(64) CHARACTER SET ascii COLLATE ascii_bin NOT NULL COMMENT '活动唯一编码',
  `activity_type` int(11) NOT NULL COMMENT '活动类型：每日、每周、赛季、限时活动',
  `rank_type` int(11) NOT NULL DEFAULT '0' COMMENT '关联排行榜类型',
  `period_code` varchar(64) CHARACTER SET ascii COLLATE ascii_bin NOT NULL COMMENT '周期或活动轮次编码',
  `name` varchar(128) NOT NULL COMMENT '活动名称快照',
  `start_time` bigint(20) NOT NULL COMMENT '活动开始Unix秒',
  `end_time` bigint(20) NOT NULL COMMENT '活动结束Unix秒',
  `settle_time` bigint(20) NOT NULL DEFAULT '0' COMMENT '计划结算Unix秒，0表示未设置',
  `status` int(11) NOT NULL DEFAULT '0' COMMENT '0准备中，1进行中，2已冻结，3结算中，4发奖中，5已结算，6已关闭',
  `frozen_time` bigint(20) NOT NULL DEFAULT '0' COMMENT '实际冻结Unix秒',
  `settled_time` bigint(20) NOT NULL DEFAULT '0' COMMENT '实际结算完成Unix秒',
  `reward_finished_time` bigint(20) NOT NULL DEFAULT '0' COMMENT '奖励发放完成Unix秒',
  `last_error` varchar(512) DEFAULT NULL COMMENT '最近一次处理错误',
  `version` int(11) NOT NULL DEFAULT '0' COMMENT '乐观锁版本',
  PRIMARY KEY (`id`),
  UNIQUE KEY `uk_activity_period` (`activity_code`,`period_code`),
  KEY `idx_activity_status_time` (`status`,`start_time`,`end_time`),
  KEY `idx_activity_rank_type` (`rank_type`,`status`,`end_time`)
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COMMENT='排行榜活动实例及运行状态';

CREATE TABLE IF NOT EXISTS `rank_settlement` (
  `id` bigint(20) NOT NULL AUTO_INCREMENT COMMENT '结算记录ID',
  `activity_id` bigint(20) NOT NULL COMMENT '活动实例ID，对应activity.id',
  `player_id` bigint(20) NOT NULL COMMENT '玩家ID，对应player.id',
  `rank_no` int(11) NOT NULL COMMENT '最终名次，从1开始',
  `score` bigint(20) NOT NULL DEFAULT '0' COMMENT '结算时最终分数',
  `reward_snapshot` longtext NULL COMMENT '排行榜奖励JSON快照',
  `reward_status` int(11) NOT NULL DEFAULT '0' COMMENT '0待发放，1发送中，2已发送，3失败',
  `mail_id` bigint(20) NOT NULL DEFAULT '0' COMMENT '奖励邮件ID',
  `settled_time` bigint(20) NOT NULL COMMENT '结算Unix秒',
  `reward_attempts` int(11) NOT NULL DEFAULT '0' COMMENT '奖励发送尝试次数',
  `reward_error` varchar(512) DEFAULT NULL COMMENT '最近一次奖励发送错误',
  PRIMARY KEY (`id`),
  UNIQUE KEY `uk_rank_settlement_player` (`activity_id`,`player_id`),
  KEY `idx_rank_settlement_rank` (`activity_id`,`rank_no`),
  KEY `idx_rank_settlement_reward` (`activity_id`,`reward_status`)
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COMMENT='排行榜活动最终结算与奖励发放记录';

-- 允许在已有数据库上重新执行完整 SQL，补齐排行榜奖励快照列（兼容 MySQL 5.7）。
SET @rank_reward_snapshot_exists := (
  SELECT COUNT(*) FROM information_schema.COLUMNS
  WHERE TABLE_SCHEMA = DATABASE()
    AND TABLE_NAME = 'rank_settlement'
    AND COLUMN_NAME = 'reward_snapshot'
);
SET @rank_reward_snapshot_sql := IF(
  @rank_reward_snapshot_exists = 0,
  'ALTER TABLE `rank_settlement` ADD COLUMN `reward_snapshot` longtext NULL COMMENT ''排行榜奖励JSON快照'' AFTER `score`',
  'SELECT 1'
);
PREPARE rank_reward_snapshot_stmt FROM @rank_reward_snapshot_sql;
EXECUTE rank_reward_snapshot_stmt;
DEALLOCATE PREPARE rank_reward_snapshot_stmt;


-- 导出  表 zombie_game.player 结构
CREATE TABLE IF NOT EXISTS `player` (
  `id` bigint(20) NOT NULL DEFAULT '10000' COMMENT 'playerId',
  `accountId` bigint(20) NOT NULL DEFAULT '0' COMMENT '账号ID',
  `name` varchar(128) DEFAULT NULL COMMENT '用户名字',
  `avatarId` int(11) NOT NULL DEFAULT '0' COMMENT '头像ID，0表示未设置',
  `createTime` bigint(20) NOT NULL DEFAULT '0' COMMENT '创建角色Unix秒时间戳，0表示未知',
  `online_seconds` bigint(20) unsigned NOT NULL DEFAULT '0' COMMENT '角色累计在线时长，单位秒',
  `status` int(11) NOT NULL DEFAULT '0' COMMENT '账号的状态',
  `baseLevel` int(11) NOT NULL DEFAULT '1' COMMENT '基地等级',
  `base_exp` bigint NOT NULL DEFAULT 0 COMMENT '当前基地等级内的剩余经验',
  `mainStage` int(11) NOT NULL DEFAULT '1' COMMENT '主线关卡章节编号',
  `resonanceLevel` int(11) NOT NULL DEFAULT '0' COMMENT '共鸣等级',
  `last_completed_guide_step` int(11) NOT NULL DEFAULT '-1' COMMENT '最后完成的新手引导步骤ID，-1表示未开始',
  `resonance_exp` bigint NOT NULL DEFAULT 0 COMMENT '共鸣经验',
  PRIMARY KEY (`id`),
  KEY `idx_retention_createTime` (`createTime`),
  KEY `idx_player_account_id` (`accountId`)
) ENGINE=InnoDB DEFAULT CHARSET=utf8 ROW_FORMAT=DYNAMIC;


-- 先补齐早期角色表缺失的基础字段，后续升级会使用它们定位新增列。
SELECT CONCAT_WS(', ',
    IF(COUNT(IF(column_name='avatarId',1,NULL))=0, 'ADD COLUMN avatarId int NOT NULL DEFAULT 0 COMMENT ''头像ID，0表示未设置'' AFTER name', NULL),
    IF(COUNT(IF(column_name='createTime',1,NULL))=0, 'ADD COLUMN createTime bigint NOT NULL DEFAULT 0 COMMENT ''创建角色Unix秒时间戳，0表示未知'' AFTER avatarId', NULL),
    IF(COUNT(IF(column_name='baseLevel',1,NULL))=0, 'ADD COLUMN baseLevel int NOT NULL DEFAULT 1 COMMENT ''基地等级'' AFTER status', NULL),
    IF(COUNT(IF(column_name='mainStage',1,NULL))=0, 'ADD COLUMN mainStage int NOT NULL DEFAULT 1 COMMENT ''主线关卡章节编号'' AFTER baseLevel', NULL),
    IF(COUNT(IF(column_name='resonanceLevel',1,NULL))=0, 'ADD COLUMN resonanceLevel int NOT NULL DEFAULT 0 COMMENT ''共鸣等级'' AFTER mainStage', NULL))
INTO @player_columns FROM information_schema.columns WHERE table_schema=DATABASE() AND table_name='player';
SET @player_ddl = IF(@player_columns='', 'SELECT 1', CONCAT('ALTER TABLE player ', @player_columns));
PREPARE player_stmt FROM @player_ddl;
EXECUTE player_stmt;
DEALLOCATE PREPARE player_stmt;

-- 旧服补齐累计在线时长，仅将缺失的时长初始化为 0。
SELECT COUNT(*), MAX(IS_NULLABLE = 'YES'),
       MAX(DATA_TYPE = 'bigint' AND COLUMN_TYPE LIKE '%unsigned%'
           AND IS_NULLABLE = 'NO' AND COLUMN_DEFAULT = '0')
INTO @online_seconds_exists, @online_seconds_nullable, @online_seconds_valid
FROM information_schema.COLUMNS
WHERE TABLE_SCHEMA = DATABASE() AND TABLE_NAME = 'player' AND COLUMN_NAME = 'online_seconds';

SET @online_seconds_ddl = IF(@online_seconds_nullable,
  'UPDATE `player` SET `online_seconds` = 0 WHERE `online_seconds` IS NULL', 'SELECT 1');
PREPARE online_seconds_stmt FROM @online_seconds_ddl;
EXECUTE online_seconds_stmt;
DEALLOCATE PREPARE online_seconds_stmt;

SET @online_seconds_ddl = IF(@online_seconds_valid, 'SELECT 1',
  CONCAT('ALTER TABLE `player` ', IF(@online_seconds_exists, 'MODIFY', 'ADD'),
         ' COLUMN `online_seconds` bigint unsigned NOT NULL DEFAULT 0 COMMENT ''角色累计在线时长，单位秒'' AFTER `createTime`'));
PREPARE online_seconds_stmt FROM @online_seconds_ddl;
EXECUTE online_seconds_stmt;
DEALLOCATE PREPARE online_seconds_stmt;

-- 旧服补齐基地经验，保留已有等级和经验。
SELECT COUNT(*), MAX(IS_NULLABLE = 'YES'),
       MAX(DATA_TYPE = 'bigint' AND COLUMN_TYPE NOT LIKE '%unsigned%'
           AND IS_NULLABLE = 'NO' AND COLUMN_DEFAULT = '0')
INTO @base_exp_exists, @base_exp_nullable, @base_exp_valid
FROM information_schema.COLUMNS
WHERE TABLE_SCHEMA = DATABASE() AND TABLE_NAME = 'player' AND COLUMN_NAME = 'base_exp';

SET @base_exp_ddl = IF(@base_exp_nullable,
  'UPDATE `player` SET `base_exp` = 0 WHERE `base_exp` IS NULL', 'SELECT 1');
PREPARE base_exp_statement FROM @base_exp_ddl;
EXECUTE base_exp_statement;
DEALLOCATE PREPARE base_exp_statement;

SET @base_exp_ddl = IF(@base_exp_valid, 'SELECT 1',
  CONCAT('ALTER TABLE `player` ', IF(@base_exp_exists, 'MODIFY', 'ADD'),
         ' COLUMN `base_exp` bigint NOT NULL DEFAULT 0 COMMENT ''当前基地等级内的剩余经验'' AFTER `baseLevel`'));
PREPARE base_exp_statement FROM @base_exp_ddl;
EXECUTE base_exp_statement;
DEALLOCATE PREPARE base_exp_statement;

-- 已有玩家表缺少引导进度列时补列，保留现有进度。
SET @guide_progress_ddl = IF(
  EXISTS(SELECT 1 FROM information_schema.COLUMNS
         WHERE TABLE_SCHEMA=DATABASE() AND TABLE_NAME='player' AND COLUMN_NAME='last_completed_guide_step'),
  'SELECT 1',
  'ALTER TABLE `player` ADD COLUMN `last_completed_guide_step` int(11) NOT NULL DEFAULT -1 COMMENT ''最后完成的新手引导步骤ID，-1表示未开始'' AFTER `resonanceLevel`'
);
PREPARE guide_progress_statement FROM @guide_progress_ddl;
EXECUTE guide_progress_statement;
DEALLOCATE PREPARE guide_progress_statement;

-- 已有玩家表缺少共鸣经验列时补列，保留已保存的共鸣经验。
SET @resonance_exp_ddl = IF(
  EXISTS(SELECT 1 FROM information_schema.COLUMNS
         WHERE TABLE_SCHEMA=DATABASE() AND TABLE_NAME='player' AND COLUMN_NAME='resonance_exp'),
  'SELECT 1',
  'ALTER TABLE `player` ADD COLUMN `resonance_exp` bigint NOT NULL DEFAULT 0 COMMENT ''共鸣经验'''
);
PREPARE resonance_exp_statement FROM @resonance_exp_ddl;
EXECUTE resonance_exp_statement;
DEALLOCATE PREPARE resonance_exp_statement;

-- 玩家物品：货币、材料、宝箱、装备和皮肤共用；quantity 包含正在使用的那一件。
-- is_on_use：装备表示已穿戴，皮肤表示当前启用，其他物品保持为0。
-- 旧云存档 ItemDateList.key 对应 item_id，stack 对应 quantity；dictKey 由客户端重新生成。
CREATE TABLE IF NOT EXISTS `player_item` (
  `id` bigint(20) unsigned NOT NULL AUTO_INCREMENT COMMENT '记录ID',
  `player_id` bigint(20) NOT NULL COMMENT '玩家ID',
  `item_id` int(11) NOT NULL COMMENT 'Item配置表ID',
  `affix_id` int(11) DEFAULT NULL COMMENT '宝石词缀配置ID（GemID.ID），非宝石为NULL',
  `quantity` bigint(20) unsigned NOT NULL DEFAULT '0' COMMENT '拥有数量',
  `is_on_use` tinyint(1) NOT NULL DEFAULT '0' COMMENT '是否正在使用：0否，1装备穿戴或皮肤启用',
  `last_daily_grant_date` datetime(6) NULL COMMENT '上次每日体力赠送判定日期，仅恢复类物品使用',
  `stamina_settled_at` datetime(6) NULL COMMENT '上次体力恢复结算时间（UTC），仅恢复类物品使用',
  `aggregate_item_id` int(11) GENERATED ALWAYS AS (CASE WHEN `affix_id` IS NULL THEN `item_id` ELSE NULL END) STORED COMMENT '普通物品聚合唯一键',
  PRIMARY KEY (`id`),
  UNIQUE KEY `uk_player_item_aggregate` (`player_id`,`aggregate_item_id`),
  UNIQUE KEY `uk_player_item_owner_id` (`player_id`,`id`),
  KEY `idx_player_item_item` (`player_id`,`item_id`),
  KEY `idx_player_item_affix` (`player_id`,`affix_id`,`item_id`,`quantity`)
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COMMENT='玩家道具背包';

-- 每条记录表示一个怪物图鉴条目已解锁。
CREATE TABLE IF NOT EXISTS `player_monster_atlas` (
  `player_id` bigint NOT NULL COMMENT '玩家ID',
  `atlas_id` int NOT NULL COMMENT 'MonsterAtlas.ID',
  `unlocked_at` datetime(6) NOT NULL DEFAULT CURRENT_TIMESTAMP(6) COMMENT '首次解锁时间',
  `seen_version` bigint NOT NULL DEFAULT 0 COMMENT '已查看的图鉴提示版本',
  PRIMARY KEY (`player_id`,`atlas_id`),
  CONSTRAINT `fk_player_monster_atlas_player`
    FOREIGN KEY (`player_id`) REFERENCES `player` (`id`) ON DELETE CASCADE
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COMMENT='玩家怪物图鉴解锁记录';

-- Existing installations: add the field when this table predates seen_version.
SET @atlas_seen_version_exists = EXISTS (
  SELECT 1 FROM information_schema.COLUMNS
  WHERE TABLE_SCHEMA = DATABASE() AND TABLE_NAME = 'player_monster_atlas' AND COLUMN_NAME = 'seen_version'
);
SET @atlas_seen_version_ddl = IF(
  @atlas_seen_version_exists,
  'SELECT 1',
  'ALTER TABLE `player_monster_atlas` ADD COLUMN `seen_version` bigint NOT NULL DEFAULT 0 COMMENT ''已查看的图鉴提示版本'' AFTER `unlocked_at`'
);
PREPARE atlas_seen_version_stmt FROM @atlas_seen_version_ddl;
EXECUTE atlas_seen_version_stmt;
DEALLOCATE PREPARE atlas_seen_version_stmt;

-- 每个角色只记录一次元素反应的首次解锁，主线和爬塔共用。
CREATE TABLE IF NOT EXISTS `player_elemental_reaction` (
  `player_id` bigint NOT NULL COMMENT '玩家ID',
  `reaction_id` int NOT NULL COMMENT 'ElementalReaction.ID',
  `unlocked_at` datetime(6) NOT NULL DEFAULT CURRENT_TIMESTAMP(6) COMMENT '首次解锁时间',
  PRIMARY KEY (`player_id`,`reaction_id`),
  CONSTRAINT `fk_player_elemental_reaction_player`
    FOREIGN KEY (`player_id`) REFERENCES `player` (`id`) ON DELETE CASCADE
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COMMENT='玩家元素反应图鉴解锁记录';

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
  `item_changes_json` longtext NULL COMMENT '技能升级实际材料扣除快照',
  `response_json` longtext NOT NULL COMMENT '首次执行的完整响应快照',
  `created_at` datetime(6) NOT NULL,
  `completed_at` datetime(6) NULL,
  `expires_at` datetime(6) NOT NULL,
  PRIMARY KEY (`player_id`,`operation_id`),
  KEY `idx_skill_upgrade_operation_expiry` (`expires_at`),
  KEY `idx_operation_created_at` (`created_at`),
  CONSTRAINT `fk_skill_upgrade_operation_player`
    FOREIGN KEY (`player_id`) REFERENCES `player` (`id`) ON DELETE CASCADE
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COMMENT='技能升级经济操作幂等记录';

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
  `trap_id` int(11) NOT NULL COMMENT '陷阱 ID，操作 3 为 TrapGrid.ID',
  `operation_type` tinyint unsigned NOT NULL COMMENT '1解锁陷阱，2升级陷阱，3解锁上阵格子',
  `expected_level` smallint(5) unsigned NOT NULL COMMENT '请求发起时的陷阱等级，0表示未解锁',
  `request_hash` char(64) CHARACTER SET ascii COLLATE ascii_bin NOT NULL COMMENT '规范化请求内容的SHA-256',
  `result_status` int(11) NOT NULL DEFAULT '-1' COMMENT '-1处理中，其他为业务结果码',
  `cost_snapshot_json` longtext NULL COMMENT '服务端实际扣除的材料快照',
  `item_changes_json` longtext NULL COMMENT '陷阱解锁或升级实际材料扣除快照',
  `response_json` longtext NOT NULL COMMENT '首次执行的完整响应快照',
  `created_at` datetime(6) NOT NULL,
  `completed_at` datetime(6) NULL,
  `expires_at` datetime(6) NOT NULL,
  PRIMARY KEY (`player_id`,`operation_id`),
  KEY `idx_trap_operation_expiry` (`expires_at`),
  KEY `idx_operation_created_at` (`created_at`),
  CONSTRAINT `fk_player_trap_operation_player`
    FOREIGN KEY (`player_id`) REFERENCES `player` (`id`) ON DELETE CASCADE
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COMMENT='陷阱解锁和升级操作幂等记录';

-- 每个玩家保存一套陷阱上阵布局。等级仍从 player_trap 读取。
CREATE TABLE IF NOT EXISTS `player_trap_layout` (
  `player_id` bigint(20) NOT NULL COMMENT '玩家ID',
  `placements_json` longtext NOT NULL COMMENT '陷阱及占用格子列表，空布局为 []',
  `unlocked_cell_ids_json` longtext NULL COMMENT '额外已解锁的 TrapGrid.ID 列表，NULL 继承旧布局占格',
  `version` bigint(20) unsigned NOT NULL DEFAULT '0' COMMENT '布局版本号',
  `updated_at` datetime(6) NOT NULL DEFAULT CURRENT_TIMESTAMP(6) ON UPDATE CURRENT_TIMESTAMP(6),
  PRIMARY KEY (`player_id`),
  CONSTRAINT `fk_player_trap_layout_player`
    FOREIGN KEY (`player_id`) REFERENCES `player` (`id`) ON DELETE CASCADE
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COMMENT='玩家陷阱上阵布局';

-- NULL 表示升级前的布局。首次修改布局或购买格子时，保留原来已占用的格子。
SET @grid_upgrade = (
  SELECT CASE
    WHEN COUNT(*) = 0 THEN 'ALTER TABLE `player_trap_layout` ADD COLUMN `unlocked_cell_ids_json` longtext NULL COMMENT ''额外已解锁的 TrapGrid.ID 列表，NULL 继承旧布局占格'' AFTER `placements_json`'
    WHEN MAX(DATA_TYPE) <> 'longtext' OR MAX(IS_NULLABLE) <> 'YES' OR MAX(ORDINAL_POSITION) <> 3 OR
         MAX(COLUMN_COMMENT) <> '额外已解锁的 TrapGrid.ID 列表，NULL 继承旧布局占格'
      THEN 'ALTER TABLE `player_trap_layout` MODIFY COLUMN `unlocked_cell_ids_json` longtext NULL COMMENT ''额外已解锁的 TrapGrid.ID 列表，NULL 继承旧布局占格'' AFTER `placements_json`'
    ELSE 'SELECT 1' END
  FROM information_schema.columns
  WHERE table_schema=DATABASE() AND table_name='player_trap_layout' AND column_name='unlocked_cell_ids_json'
);
PREPARE grid_upgrade FROM @grid_upgrade;
EXECUTE grid_upgrade;
DEALLOCATE PREPARE grid_upgrade;

SET @grid_upgrade = (
  SELECT IF(COUNT(*) = 2, 'SELECT 1',
    'ALTER TABLE `player_trap_operation` MODIFY COLUMN `trap_id` int NOT NULL COMMENT ''陷阱 ID，操作 3 为 TrapGrid.ID'', MODIFY COLUMN `operation_type` tinyint unsigned NOT NULL COMMENT ''1解锁陷阱，2升级陷阱，3解锁上阵格子''')
  FROM information_schema.columns
  WHERE table_schema=DATABASE() AND table_name='player_trap_operation' AND
    ((column_name='trap_id' AND column_comment='陷阱 ID，操作 3 为 TrapGrid.ID') OR
     (column_name='operation_type' AND column_comment='1解锁陷阱，2升级陷阱，3解锁上阵格子'))
);
PREPARE grid_upgrade FROM @grid_upgrade;
EXECUTE grid_upgrade;
DEALLOCATE PREPARE grid_upgrade;

-- 玩家天赋节点：一行对应 TalentTree 配置中的一个节点。
-- 仅保存玩家当前选中分支的节点；level=0 表示节点已初始化但尚未加点。
-- 天赋点作为特殊道具保存于 player_item，本表不重复保存点数余额。
CREATE TABLE IF NOT EXISTS `player_talent_node` (
  `player_id` bigint(20) NOT NULL COMMENT '玩家ID',
  `season_id` int(11) NOT NULL COMMENT 'TalentTree.Season',
  `tree_type` int(11) NOT NULL COMMENT 'TalentTree.TreeType',
  `tree_id` int(11) NOT NULL COMMENT 'TalentTree.TreeID',
  `talent_id` int(11) NOT NULL COMMENT 'TalentTree.TalentID',
  `level` smallint(5) unsigned NOT NULL DEFAULT '0' COMMENT '节点当前等级，0表示尚未加点',
  `revision` bigint(20) unsigned NOT NULL DEFAULT '0' COMMENT '同一玩家同一赛季整套天赋版本',
  `created_at` datetime(6) NOT NULL DEFAULT CURRENT_TIMESTAMP(6),
  `updated_at` datetime(6) NOT NULL DEFAULT CURRENT_TIMESTAMP(6) ON UPDATE CURRENT_TIMESTAMP(6),
  PRIMARY KEY (`player_id`,`season_id`,`talent_id`),
  KEY `idx_player_talent_tree` (`player_id`,`season_id`,`tree_type`,`tree_id`),
  CONSTRAINT `fk_player_talent_node_player`
    FOREIGN KEY (`player_id`) REFERENCES `player` (`id`) ON DELETE CASCADE
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COMMENT='玩家天赋节点';

-- 天赋保存会扣除或返还天赋点道具，使用 operation_id 保证客户端重试不会重复结算。
-- request_hash 用于拒绝同一个 operation_id 携带不同天赋方案的请求。
CREATE TABLE IF NOT EXISTS `player_talent_operation` (
  `player_id` bigint(20) NOT NULL COMMENT '玩家ID',
  `operation_id` char(32) CHARACTER SET ascii COLLATE ascii_bin NOT NULL COMMENT '客户端幂等操作ID',
  `season_id` int(11) NOT NULL COMMENT '本次保存的TalentTree.Season',
  `request_hash` char(64) CHARACTER SET ascii COLLATE ascii_bin NOT NULL COMMENT '规范化请求内容的SHA-256',
  `result_status` int(11) NOT NULL DEFAULT '-1' COMMENT '-1处理中，其他为领域结果',
  `response_json` longtext NOT NULL COMMENT '首次执行的响应快照',
  `item_changes_json` longtext NULL COMMENT '天赋点变动快照（负数扣除，正数返还）',
  `created_at` datetime(6) NOT NULL,
  `completed_at` datetime(6) NULL,
  `expires_at` datetime(6) NOT NULL,
  PRIMARY KEY (`player_id`,`operation_id`),
  KEY `idx_player_talent_operation_expiry` (`expires_at`),
  KEY `idx_operation_created_at` (`created_at`),
  CONSTRAINT `fk_player_talent_operation_player`
    FOREIGN KEY (`player_id`) REFERENCES `player` (`id`) ON DELETE CASCADE
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COMMENT='天赋保存经济操作幂等记录';

-- 已有数据库升级：早期仅创建了 player_talent_node 表但缺少 revision 列，
-- 这里自动补齐；重复执行主文件不会重复 ADD。
SET @talent_revision_exists := (
  SELECT COUNT(*) FROM information_schema.COLUMNS
  WHERE TABLE_SCHEMA = DATABASE() AND TABLE_NAME = 'player_talent_node' AND COLUMN_NAME = 'revision'
);
SET @talent_revision_sql := IF(
  @talent_revision_exists = 0,
  'ALTER TABLE `player_talent_node` ADD COLUMN `revision` bigint(20) unsigned NOT NULL DEFAULT ''0'' COMMENT ''同一玩家同一赛季整套天赋版本'' AFTER `level`',
  'SELECT 1'
);
PREPARE talent_revision_stmt FROM @talent_revision_sql;
EXECUTE talent_revision_stmt;
DEALLOCATE PREPARE talent_revision_stmt;

-- 已有数据库升级：重复执行不会重置物品数量或使用状态。
SET @item_ddl=IF(EXISTS(SELECT 1 FROM information_schema.COLUMNS WHERE TABLE_SCHEMA=DATABASE() AND TABLE_NAME='player_item' AND COLUMN_NAME='is_on_use'),'SELECT 1','ALTER TABLE `player_item` ADD COLUMN `is_on_use` tinyint(1) NOT NULL DEFAULT 0 COMMENT ''是否正在使用：0否，1装备穿戴或皮肤启用'' AFTER `quantity`');
PREPARE item_stmt FROM @item_ddl;
EXECUTE item_stmt;
DEALLOCATE PREPARE item_stmt;
SET @item_ddl=IF(EXISTS(SELECT 1 FROM information_schema.COLUMNS WHERE TABLE_SCHEMA=DATABASE() AND TABLE_NAME='player_item' AND COLUMN_NAME='last_daily_grant_date'),'SELECT 1','ALTER TABLE `player_item` ADD COLUMN `last_daily_grant_date` datetime(6) NULL COMMENT ''上次每日体力赠送判定日期，仅恢复类物品使用'' AFTER `is_on_use`');
PREPARE item_stmt FROM @item_ddl;
EXECUTE item_stmt;
DEALLOCATE PREPARE item_stmt;
SET @item_ddl=IF(EXISTS(SELECT 1 FROM information_schema.COLUMNS WHERE TABLE_SCHEMA=DATABASE() AND TABLE_NAME='player_item' AND COLUMN_NAME='stamina_settled_at'),'SELECT 1','ALTER TABLE `player_item` ADD COLUMN `stamina_settled_at` datetime(6) NULL COMMENT ''上次体力恢复结算时间（UTC），仅恢复类物品使用'' AFTER `last_daily_grant_date`');
PREPARE item_stmt FROM @item_ddl;
EXECUTE item_stmt;
DEALLOCATE PREPARE item_stmt;

-- 已有数据库升级：普通物品继续按item_id聚合，宝石允许同item_id多实例。
SET @item_ddl=IF(EXISTS(SELECT 1 FROM information_schema.COLUMNS WHERE TABLE_SCHEMA=DATABASE() AND TABLE_NAME='player_item' AND COLUMN_NAME='affix_id'),'SELECT 1','ALTER TABLE `player_item` ADD COLUMN `affix_id` int(11) NULL COMMENT ''宝石词缀配置ID（GemID.ID），非宝石为NULL'' AFTER `item_id`');
PREPARE item_stmt FROM @item_ddl;
EXECUTE item_stmt;
DEALLOCATE PREPARE item_stmt;
SET @item_ddl=IF(EXISTS(SELECT 1 FROM information_schema.REFERENTIAL_CONSTRAINTS WHERE CONSTRAINT_SCHEMA=DATABASE() AND TABLE_NAME='player_equipment_slot' AND CONSTRAINT_NAME='fk_player_equipment_slot_item'),'ALTER TABLE `player_equipment_slot` DROP FOREIGN KEY `fk_player_equipment_slot_item`','SELECT 1');
PREPARE item_stmt FROM @item_ddl;
EXECUTE item_stmt;
DEALLOCATE PREPARE item_stmt;
SET @item_ddl=IF(EXISTS(SELECT 1 FROM information_schema.STATISTICS WHERE TABLE_SCHEMA=DATABASE() AND TABLE_NAME='player_item' AND INDEX_NAME='uk_player_item'),'ALTER TABLE `player_item` DROP INDEX `uk_player_item`','SELECT 1');
PREPARE item_stmt FROM @item_ddl;
EXECUTE item_stmt;
DEALLOCATE PREPARE item_stmt;
SET @item_ddl=IF(EXISTS(SELECT 1 FROM information_schema.COLUMNS WHERE TABLE_SCHEMA=DATABASE() AND TABLE_NAME='player_item' AND COLUMN_NAME='aggregate_item_id'),'SELECT 1','ALTER TABLE `player_item` ADD COLUMN `aggregate_item_id` int(11) GENERATED ALWAYS AS (CASE WHEN `affix_id` IS NULL THEN `item_id` ELSE NULL END) STORED COMMENT ''普通物品聚合唯一键'' AFTER `stamina_settled_at`');
PREPARE item_stmt FROM @item_ddl;
EXECUTE item_stmt;
DEALLOCATE PREPARE item_stmt;
SET @item_ddl=IF(EXISTS(SELECT 1 FROM information_schema.STATISTICS WHERE TABLE_SCHEMA=DATABASE() AND TABLE_NAME='player_item' AND INDEX_NAME='uk_player_item_aggregate'),'SELECT 1','ALTER TABLE `player_item` ADD UNIQUE KEY `uk_player_item_aggregate` (`player_id`,`aggregate_item_id`)');
PREPARE item_stmt FROM @item_ddl;
EXECUTE item_stmt;
DEALLOCATE PREPARE item_stmt;
SET @item_ddl=IF(EXISTS(SELECT 1 FROM information_schema.STATISTICS WHERE TABLE_SCHEMA=DATABASE() AND TABLE_NAME='player_item' AND INDEX_NAME='uk_player_item_owner_id'),'SELECT 1','ALTER TABLE `player_item` ADD UNIQUE KEY `uk_player_item_owner_id` (`player_id`,`id`)');
PREPARE item_stmt FROM @item_ddl;
EXECUTE item_stmt;
DEALLOCATE PREPARE item_stmt;
SET @item_ddl=IF(EXISTS(SELECT 1 FROM information_schema.STATISTICS WHERE TABLE_SCHEMA=DATABASE() AND TABLE_NAME='player_item' AND INDEX_NAME='idx_player_item_item'),'SELECT 1','ALTER TABLE `player_item` ADD KEY `idx_player_item_item` (`player_id`,`item_id`)');
PREPARE item_stmt FROM @item_ddl;
EXECUTE item_stmt;
DEALLOCATE PREPARE item_stmt;

-- 登录按账号找角色。宝石索引保留原前缀，InnoDB 二级索引已包含主键 id。
SELECT COUNT(*), GROUP_CONCAT(COLUMN_NAME ORDER BY SEQ_IN_INDEX),
       MIN(NON_UNIQUE = 1 AND INDEX_TYPE = 'BTREE' AND SUB_PART IS NULL AND COLLATION = 'A')
INTO @idx_parts, @idx_columns, @idx_valid
FROM information_schema.STATISTICS
WHERE TABLE_SCHEMA = DATABASE() AND TABLE_NAME = 'player' AND INDEX_NAME = 'idx_player_account_id';
SET @lookup_ddl = IF(@idx_parts = 1 AND @idx_columns = 'accountId' AND @idx_valid = 1,
    'SELECT 1',
    CONCAT('ALTER TABLE `player` ',
           IF(@idx_parts > 0, 'DROP INDEX `idx_player_account_id`, ', ''),
           'ADD INDEX `idx_player_account_id` (`accountId`), ALGORITHM=INPLACE, LOCK=NONE'));
PREPARE lookup_stmt FROM @lookup_ddl;
EXECUTE lookup_stmt;
DEALLOCATE PREPARE lookup_stmt;

SELECT COUNT(*), GROUP_CONCAT(COLUMN_NAME ORDER BY SEQ_IN_INDEX),
       MIN(NON_UNIQUE = 1 AND INDEX_TYPE = 'BTREE' AND SUB_PART IS NULL AND COLLATION = 'A')
INTO @idx_parts, @idx_columns, @idx_valid
FROM information_schema.STATISTICS
WHERE TABLE_SCHEMA = DATABASE() AND TABLE_NAME = 'player_item' AND INDEX_NAME = 'idx_player_item_affix';
SET @lookup_ddl = IF(@idx_parts = 4 AND @idx_columns = 'player_id,affix_id,item_id,quantity' AND @idx_valid = 1,
    'SELECT 1',
    CONCAT('ALTER TABLE `player_item` ',
           IF(@idx_parts > 0, 'DROP INDEX `idx_player_item_affix`, ', ''),
           'ADD INDEX `idx_player_item_affix` (`player_id`,`affix_id`,`item_id`,`quantity`), ALGORITHM=INPLACE, LOCK=NONE'));
PREPARE lookup_stmt FROM @lookup_ddl;
EXECUTE lookup_stmt;
DEALLOCATE PREPARE lookup_stmt;

-- 玩家装备槽：每个玩家固定拥有1~6类型各一个槽位。
-- slot_level 初始为0，最高100；equipped_item_id 为空表示未穿戴装备。
CREATE TABLE IF NOT EXISTS `player_equipment_slot` (
  `player_id` bigint(20) NOT NULL COMMENT '玩家ID',
  `slot_type` tinyint(3) unsigned NOT NULL COMMENT '装备槽类型：1~6，对应Item表装备类型',
  `slot_level` tinyint(3) unsigned NOT NULL DEFAULT '0' COMMENT '槽位等级：0~100',
  `equipped_item_id` int(11) DEFAULT NULL COMMENT '当前穿戴的Item配置表ID，NULL表示未穿戴',
  `created_at` datetime(6) NOT NULL DEFAULT CURRENT_TIMESTAMP(6),
  `updated_at` datetime(6) NOT NULL DEFAULT CURRENT_TIMESTAMP(6) ON UPDATE CURRENT_TIMESTAMP(6),
  PRIMARY KEY (`player_id`,`slot_type`),
  UNIQUE KEY `uk_player_equipment_item` (`player_id`,`equipped_item_id`),
  CONSTRAINT `fk_player_equipment_slot_player` FOREIGN KEY (`player_id`) REFERENCES `player` (`id`) ON DELETE CASCADE,
  CONSTRAINT `chk_player_equipment_slot_type` CHECK (`slot_type` BETWEEN 1 AND 6),
  CONSTRAINT `chk_player_equipment_slot_level_0_100` CHECK (`slot_level` BETWEEN 0 AND 100)
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COMMENT='玩家六类装备槽及槽位等级';

CREATE TABLE IF NOT EXISTS `player_equipment_upgrade_record` (
  `player_id` bigint NOT NULL COMMENT '玩家ID',
  `slot_type` tinyint unsigned NOT NULL COMMENT '装备槽类型：1~6',
  `previous_level` tinyint unsigned NOT NULL COMMENT '升级前等级',
  `target_level` tinyint unsigned NOT NULL COMMENT '升级后等级',
  `item_changes_json` longtext NOT NULL COMMENT '升级实际扣费及各道具变动前后余额',
  `created_at` datetime(6) NOT NULL DEFAULT CURRENT_TIMESTAMP(6) COMMENT '升级时间（UTC）',
  PRIMARY KEY (`player_id`,`slot_type`,`target_level`),
  KEY `idx_equipment_upgrade_time` (`player_id`,`created_at`),
  CONSTRAINT `fk_equipment_upgrade_player` FOREIGN KEY (`player_id`) REFERENCES `player` (`id`) ON DELETE CASCADE,
  CONSTRAINT `chk_equipment_upgrade_slot` CHECK (`slot_type` BETWEEN 1 AND 6),
  CONSTRAINT `chk_equipment_upgrade_level` CHECK (`target_level` BETWEEN 1 AND 100 AND `target_level` = `previous_level` + 1)
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COMMENT='装备槽升级扣费记录';

CREATE TABLE IF NOT EXISTS `player_equipment_decompose_operation` (
  `player_id` bigint(20) NOT NULL COMMENT '玩家ID',
  `operation_id` varchar(64) NOT NULL COMMENT '客户端幂等操作ID',
  `item_id` int(11) NOT NULL COMMENT '分解的Item配置表ID',
  `result_status` int(11) NOT NULL DEFAULT '-1' COMMENT '-1处理中，其他为领域结果',
  `response_json` text NOT NULL COMMENT '幂等响应快照',
  `item_changes_json` longtext NULL COMMENT '分解装备扣除快照（发奖前）',
  `created_at` datetime(6) NOT NULL,
  `completed_at` datetime(6) NULL,
  `expires_at` datetime(6) NOT NULL,
  PRIMARY KEY (`player_id`,`operation_id`),
  KEY `idx_player_equipment_decompose_expiry` (`expires_at`),
  KEY `idx_operation_created_at` (`created_at`),
  CONSTRAINT `fk_player_equipment_decompose_player`
    FOREIGN KEY (`player_id`) REFERENCES `player` (`id`) ON DELETE CASCADE
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COMMENT='装备分解幂等操作';

CREATE TABLE IF NOT EXISTS `player_gem_slot` (
  `player_id` bigint(20) NOT NULL,
  `equip_type` tinyint(3) unsigned NOT NULL,
  `slot_index` tinyint(3) unsigned NOT NULL,
  `gem_item_id` bigint(20) unsigned NOT NULL,
  `created_at` datetime(6) NOT NULL DEFAULT CURRENT_TIMESTAMP(6),
  `updated_at` datetime(6) NOT NULL DEFAULT CURRENT_TIMESTAMP(6) ON UPDATE CURRENT_TIMESTAMP(6),
  PRIMARY KEY (`player_id`,`equip_type`,`slot_index`),
  UNIQUE KEY `uk_player_gem_slot_instance` (`player_id`,`gem_item_id`),
  CONSTRAINT `fk_player_gem_slot_player` FOREIGN KEY (`player_id`) REFERENCES `player` (`id`) ON DELETE CASCADE,
  CONSTRAINT `fk_player_gem_slot_item` FOREIGN KEY (`player_id`,`gem_item_id`) REFERENCES `player_item` (`player_id`,`id`) ON DELETE CASCADE,
  CONSTRAINT `chk_player_gem_slot_equip_type` CHECK (`equip_type` BETWEEN 1 AND 6),
  CONSTRAINT `chk_player_gem_slot_index` CHECK (`slot_index` BETWEEN 0 AND 4)
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COMMENT='玩家宝石镶嵌槽';

CREATE TABLE IF NOT EXISTS `player_gem_operation` (
  `player_id` bigint(20) NOT NULL,
  `operation_id` char(32) CHARACTER SET ascii COLLATE ascii_bin NOT NULL,
  `operation_type` tinyint(3) unsigned NOT NULL,
  `request_hash` char(64) CHARACTER SET ascii COLLATE ascii_bin NOT NULL,
  `result_status` int(11) NOT NULL DEFAULT -1,
  `response_json` longtext NOT NULL,
  `item_changes_json` longtext NULL COMMENT '合成消耗的宝石实例及词条快照',
  `created_at` datetime(6) NOT NULL,
  `completed_at` datetime(6) NULL,
  `expires_at` datetime(6) NOT NULL,
  PRIMARY KEY (`player_id`,`operation_id`),
  KEY `idx_player_gem_operation_expiry` (`expires_at`),
  KEY `idx_operation_created_at` (`created_at`),
  CONSTRAINT `fk_player_gem_operation_player` FOREIGN KEY (`player_id`) REFERENCES `player` (`id`) ON DELETE CASCADE
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COMMENT='宝石经济操作幂等记录';

-- 保留已有强化等级，仅修改新槽位的默认值和等级下限。
SET @slot_ddl = IF(EXISTS(
  SELECT 1 FROM information_schema.COLUMNS
  WHERE TABLE_SCHEMA=DATABASE() AND TABLE_NAME='player_equipment_slot'
    AND COLUMN_NAME='slot_level' AND (COLUMN_DEFAULT IS NULL OR COLUMN_DEFAULT <> '0' OR COLUMN_COMMENT <> '槽位等级：0~100')
), 'ALTER TABLE player_equipment_slot MODIFY COLUMN slot_level TINYINT UNSIGNED NOT NULL DEFAULT 0 COMMENT ''槽位等级：0~100''', 'SELECT 1');
PREPARE slot_stmt FROM @slot_ddl;
EXECUTE slot_stmt;
DEALLOCATE PREPARE slot_stmt;

-- 5.7 不保存 CHECK；仅在存在旧版约束时替换，避免在 5.7 执行 DROP CHECK。
SET @slot_ddl = IF(EXISTS(
  SELECT 1 FROM information_schema.TABLE_CONSTRAINTS
  WHERE CONSTRAINT_SCHEMA=DATABASE() AND TABLE_NAME='player_equipment_slot'
    AND CONSTRAINT_TYPE='CHECK' AND CONSTRAINT_NAME='chk_player_equipment_slot_level'
), 'ALTER TABLE player_equipment_slot DROP CHECK chk_player_equipment_slot_level, ADD CONSTRAINT chk_player_equipment_slot_level_0_100 CHECK (slot_level BETWEEN 0 AND 100)', 'SELECT 1');
PREPARE slot_stmt FROM @slot_ddl;
EXECUTE slot_stmt;
DEALLOCATE PREPARE slot_stmt;

-- MySQL 5.7会忽略CHECK约束，使用触发器确保槽位类型和等级边界真实生效。
DROP TRIGGER IF EXISTS `trg_player_equipment_slot_bi`;
DROP TRIGGER IF EXISTS `trg_player_equipment_slot_bu`;
DROP TRIGGER IF EXISTS `trg_player_equipment_slot_player_ai`;
DELIMITER //
CREATE TRIGGER `trg_player_equipment_slot_bi`
BEFORE INSERT ON `player_equipment_slot`
FOR EACH ROW
BEGIN
  IF NEW.`slot_type` < 1 OR NEW.`slot_type` > 6 THEN
    SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT = 'equipment slot_type must be between 1 and 6';
  END IF;
  IF NEW.`slot_level` > 100 THEN
    SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT = 'equipment slot_level must be between 0 and 100';
  END IF;
END//
CREATE TRIGGER `trg_player_equipment_slot_bu`
BEFORE UPDATE ON `player_equipment_slot`
FOR EACH ROW
BEGIN
  IF NEW.`slot_type` < 1 OR NEW.`slot_type` > 6 THEN
    SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT = 'equipment slot_type must be between 1 and 6';
  END IF;
  IF NEW.`slot_level` > 100 THEN
    SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT = 'equipment slot_level must be between 0 and 100';
  END IF;
END//
CREATE TRIGGER `trg_player_equipment_slot_player_ai`
AFTER INSERT ON `player`
FOR EACH ROW
BEGIN
  INSERT IGNORE INTO `player_equipment_slot` (`player_id`,`slot_type`) VALUES
    (NEW.`id`,1),(NEW.`id`,2),(NEW.`id`,3),
    (NEW.`id`,4),(NEW.`id`,5),(NEW.`id`,6);
END//
DELIMITER ;

-- 为已有玩家补齐六个装备槽；重复执行不会覆盖槽位等级或已穿戴装备。
INSERT IGNORE INTO `player_equipment_slot` (`player_id`,`slot_type`)
SELECT p.`id`, slot_types.`slot_type`
FROM `player` p
CROSS JOIN (
  SELECT 1 AS `slot_type` UNION ALL SELECT 2 UNION ALL SELECT 3
  UNION ALL SELECT 4 UNION ALL SELECT 5 UNION ALL SELECT 6
) slot_types;

CREATE TABLE IF NOT EXISTS `player_character` (
  `id` bigint(20) NOT NULL AUTO_INCREMENT COMMENT '角色实例ID',
  `player_id` bigint(20) NOT NULL COMMENT '玩家ID',
  `character_id` int(11) NOT NULL COMMENT '角色配置ID',
  `star` tinyint(3) unsigned NOT NULL DEFAULT '0' COMMENT '角色星级',
  PRIMARY KEY (`id`),
  UNIQUE KEY `uk_player_character` (`player_id`,`character_id`)
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COMMENT='玩家拥有的角色';

CREATE TABLE IF NOT EXISTS `player_gacha_state` (
  `player_id` bigint(20) NOT NULL COMMENT '玩家ID',
  `pool_id` int(11) NOT NULL COMMENT '卡池ID',
  `small_pity_count` int(10) unsigned NOT NULL DEFAULT '0',
  `big_pity_count` int(10) unsigned NOT NULL DEFAULT '0',
  `total_draw_count` bigint(20) unsigned NOT NULL DEFAULT '0',
  PRIMARY KEY (`player_id`,`pool_id`)
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COMMENT='玩家各卡池的抽奖保底状态';

CREATE TABLE IF NOT EXISTS `player_gacha_record` (
  `id` bigint(20) NOT NULL COMMENT '抽奖记录ID',
  `batch_id` bigint(20) NOT NULL COMMENT '抽奖批次ID',
  `draw_index` tinyint(3) unsigned NOT NULL DEFAULT '1',
  `player_id` bigint(20) NOT NULL,
  `pool_id` int(11) NOT NULL,
  `character_id` int(11) NOT NULL,
  `rarity` tinyint(3) unsigned NOT NULL DEFAULT '1',
  `is_new_character` tinyint(1) NOT NULL DEFAULT '0',
  `fragment_item_id` int(11) NOT NULL DEFAULT '0',
  `fragment_num` int(10) unsigned NOT NULL DEFAULT '0',
  `small_pity_count` int(10) unsigned NOT NULL DEFAULT '0',
  `big_pity_count` int(10) unsigned NOT NULL DEFAULT '0',
  `created_at` datetime NOT NULL DEFAULT CURRENT_TIMESTAMP,
  PRIMARY KEY (`id`),
  UNIQUE KEY `uk_gacha_batch_draw` (`batch_id`,`draw_index`),
  KEY `idx_retention_created_at` (`created_at`),
  KEY `idx_gacha_player_created_id` (`player_id`,`created_at`,`id`)
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COMMENT='玩家角色抽奖记录';

-- 兼容已有数据库：CREATE TABLE IF NOT EXISTS 不会为旧表补充新索引，
-- 因此在索引不存在时执行一次在线 ALTER；重复执行本文件不会重复创建。
SET @gacha_history_index_exists = (
  SELECT COUNT(*)
  FROM information_schema.statistics
  WHERE table_schema = DATABASE()
    AND table_name = 'player_gacha_record'
    AND index_name = 'idx_gacha_player_created_id'
);

SET @gacha_history_index_sql = IF(
  @gacha_history_index_exists = 0,
  'ALTER TABLE player_gacha_record ADD INDEX idx_gacha_player_created_id (player_id, created_at, id), ALGORITHM=INPLACE, LOCK=NONE',
  'SELECT 1'
);

PREPARE gacha_history_index_statement FROM @gacha_history_index_sql;
EXECUTE gacha_history_index_statement;
DEALLOCATE PREPARE gacha_history_index_statement;

CREATE TABLE IF NOT EXISTS `player_gacha_operation` (
  `id` bigint(20) NOT NULL,
  `player_id` bigint(20) NOT NULL,
  `operation_id` char(32) CHARACTER SET ascii COLLATE ascii_bin NOT NULL,
  `pool_id` int(11) NOT NULL,
  `draw_count` int(11) NOT NULL,
  `request_hash` char(64) CHARACTER SET ascii COLLATE ascii_bin NOT NULL,
  `result_status` int(11) NOT NULL DEFAULT '-1',
  `batch_id` bigint(20) NOT NULL DEFAULT '0',
  `response_json` longtext NOT NULL,
  `created_at` datetime(6) NOT NULL,
  `completed_at` datetime(6) NOT NULL,
  `expires_at` datetime(6) NOT NULL,
  PRIMARY KEY (`id`),
  UNIQUE KEY `uk_gacha_operation` (`player_id`,`operation_id`),
  KEY `idx_gacha_operation_expire` (`expires_at`)
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COMMENT='抽奖幂等操作';

CREATE TABLE IF NOT EXISTS `player_character_starup_operation` (
  `id` bigint(20) NOT NULL,
  `player_id` bigint(20) NOT NULL,
  `operation_id` char(32) CHARACTER SET ascii COLLATE ascii_bin NOT NULL,
  `character_id` int(11) NOT NULL,
  `target_star` int(11) NOT NULL,
  `request_hash` char(64) CHARACTER SET ascii COLLATE ascii_bin NOT NULL,
  `result_status` int(11) NOT NULL DEFAULT '-1',
  `previous_star` int(11) NOT NULL DEFAULT '0',
  `current_star` int(11) NOT NULL DEFAULT '0',
  `did_upgrade` tinyint(1) NOT NULL DEFAULT '0',
  `used_fragment_num` int(11) NOT NULL DEFAULT '0',
  `remaining_fragment_num` bigint(20) NOT NULL DEFAULT '0',
  `response_json` longtext NOT NULL,
  `created_at` datetime(6) NOT NULL,
  `completed_at` datetime(6) NOT NULL,
  `expires_at` datetime(6) NOT NULL,
  PRIMARY KEY (`id`),
  UNIQUE KEY `uk_character_starup_operation` (`player_id`,`operation_id`),
  KEY `idx_character_starup_operation_expire` (`expires_at`),
  KEY `idx_operation_created_at` (`created_at`)
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COMMENT='角色升星幂等操作';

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
  KEY `idx_retention_created_at` (`created_at`),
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
  `item_changes_json` longtext NULL COMMENT '补签实际扣费快照（发奖前）',
  `created_at` datetime(6) NOT NULL COMMENT '创建时间（UTC）',
  `completed_at` datetime(6) NULL COMMENT '完成时间（UTC）',
  PRIMARY KEY (`id`),
  KEY `idx_retention_created_at` (`created_at`),
  UNIQUE KEY `uk_player_sign_in_operation` (`player_id`,`operation_id`)
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COMMENT='玩家签到经济操作幂等记录';

CREATE TABLE IF NOT EXISTS `player_formation` (
  `player_id` bigint(20) NOT NULL COMMENT '玩家ID',
  `module_id` tinyint(3) unsigned NOT NULL COMMENT '玩法模块ID：0、1、2',
  `formation_id` tinyint(3) unsigned NOT NULL COMMENT '编队ID：0-4',
  `version` bigint(20) unsigned NOT NULL DEFAULT '0' COMMENT '乐观锁版本',
  `created_at` datetime(6) NOT NULL DEFAULT CURRENT_TIMESTAMP(6),
  `updated_at` datetime(6) NOT NULL DEFAULT CURRENT_TIMESTAMP(6),
  PRIMARY KEY (`player_id`,`module_id`,`formation_id`)
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COMMENT='玩家编队版本';

CREATE TABLE IF NOT EXISTS `player_formation_slot` (
  `player_id` bigint(20) NOT NULL COMMENT '玩家ID',
  `module_id` tinyint(3) unsigned NOT NULL COMMENT '玩法模块ID：0、1、2',
  `formation_id` tinyint(3) unsigned NOT NULL COMMENT '编队ID：0-4',
  `slot_index` tinyint(3) unsigned NOT NULL COMMENT '零基槽位序号',
  `character_id` int(11) NOT NULL COMMENT 'Character配置ID',
  PRIMARY KEY (`player_id`,`module_id`,`formation_id`,`slot_index`),
  UNIQUE KEY `uk_player_formation_character` (`player_id`,`module_id`,`formation_id`,`character_id`)
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COMMENT='玩家编队槽位';

/*!40101 SET SQL_MODE=IFNULL(@OLD_SQL_MODE, '') */;
/*!40014 SET FOREIGN_KEY_CHECKS=IF(@OLD_FOREIGN_KEY_CHECKS IS NULL, 1, @OLD_FOREIGN_KEY_CHECKS) */;
/*!40101 SET CHARACTER_SET_CLIENT=@OLD_CHARACTER_SET_CLIENT */;


-- 邮件系统增量升级（兼容旧库，可重复执行）
-- 新建库使用前面的完整表结构；已有库可单独执行以下邮件升级段。
-- 包含邮件字段扩展、字段类型/字符集调整、历史数据兼容、索引和附件表。
-- Select the intended ugame database before running. Compatible with MySQL 5.7; rerunnable.
SET @mail_ddl=IF(EXISTS(SELECT 1 FROM information_schema.COLUMNS WHERE TABLE_SCHEMA=DATABASE() AND TABLE_NAME='mailmessage' AND COLUMN_NAME='mailType'),'SELECT 1','ALTER TABLE mailmessage ADD COLUMN `mailType` tinyint NOT NULL DEFAULT 0 COMMENT ''0普通，1资源''');
PREPARE mail_stmt FROM @mail_ddl;
EXECUTE mail_stmt;
DEALLOCATE PREPARE mail_stmt;
SET @mail_ddl=IF(EXISTS(SELECT 1 FROM information_schema.COLUMNS WHERE TABLE_SCHEMA=DATABASE() AND TABLE_NAME='mailmessage' AND COLUMN_NAME='title'),'SELECT 1','ALTER TABLE mailmessage ADD COLUMN `title` varchar(128) NOT NULL DEFAULT '''' COMMENT ''发送时标题快照''');
PREPARE mail_stmt FROM @mail_ddl;
EXECUTE mail_stmt;
DEALLOCATE PREPARE mail_stmt;
SET @mail_ddl=IF(EXISTS(SELECT 1 FROM information_schema.COLUMNS WHERE TABLE_SCHEMA=DATABASE() AND TABLE_NAME='mailmessage' AND COLUMN_NAME='sourceType'),'SELECT 1','ALTER TABLE mailmessage ADD COLUMN `sourceType` int NOT NULL DEFAULT 0 COMMENT ''来源类型''');
PREPARE mail_stmt FROM @mail_ddl;
EXECUTE mail_stmt;
DEALLOCATE PREPARE mail_stmt;
SET @mail_ddl=IF(EXISTS(SELECT 1 FROM information_schema.COLUMNS WHERE TABLE_SCHEMA=DATABASE() AND TABLE_NAME='mailmessage' AND COLUMN_NAME='sourceKey'),'SELECT 1','ALTER TABLE mailmessage ADD COLUMN `sourceKey` varchar(128) CHARACTER SET utf8mb4 COLLATE utf8mb4_bin DEFAULT NULL COMMENT ''来源去重标识''');
PREPARE mail_stmt FROM @mail_ddl;
EXECUTE mail_stmt;
DEALLOCATE PREPARE mail_stmt;
SET @mail_ddl=IF(EXISTS(SELECT 1 FROM information_schema.COLUMNS WHERE TABLE_SCHEMA=DATABASE() AND TABLE_NAME='mailmessage' AND COLUMN_NAME='expireTime'),'SELECT 1','ALTER TABLE mailmessage ADD COLUMN `expireTime` bigint NOT NULL DEFAULT 0 COMMENT ''到期Unix秒，0仅兼容旧邮件''');
PREPARE mail_stmt FROM @mail_ddl;
EXECUTE mail_stmt;
DEALLOCATE PREPARE mail_stmt;
SET @mail_ddl=IF(EXISTS(SELECT 1 FROM information_schema.COLUMNS WHERE TABLE_SCHEMA=DATABASE() AND TABLE_NAME='mailmessage' AND COLUMN_NAME='claimTime'),'SELECT 1','ALTER TABLE mailmessage ADD COLUMN `claimTime` bigint NOT NULL DEFAULT 0 COMMENT ''附件领取Unix秒''');
PREPARE mail_stmt FROM @mail_ddl;
EXECUTE mail_stmt;
DEALLOCATE PREPARE mail_stmt;
SET @mail_ddl=IF(EXISTS(SELECT 1 FROM information_schema.COLUMNS WHERE TABLE_SCHEMA=DATABASE() AND TABLE_NAME='mailmessage' AND COLUMN_NAME='deleteTime'),'SELECT 1','ALTER TABLE mailmessage ADD COLUMN `deleteTime` bigint NOT NULL DEFAULT 0 COMMENT ''删除Unix秒''');
PREPARE mail_stmt FROM @mail_ddl;
EXECUTE mail_stmt;
DEALLOCATE PREPARE mail_stmt;
SET @mail_ddl=IF(EXISTS(SELECT 1 FROM information_schema.COLUMNS WHERE TABLE_SCHEMA=DATABASE() AND TABLE_NAME='mailmessage' AND COLUMN_NAME='deleteReason'),'SELECT 1','ALTER TABLE mailmessage ADD COLUMN `deleteReason` tinyint NOT NULL DEFAULT 0 COMMENT ''1玩家删除，2到期，3超容量''');
PREPARE mail_stmt FROM @mail_ddl;
EXECUTE mail_stmt;
DEALLOCATE PREPARE mail_stmt;
ALTER TABLE mailmessage MODIFY sendTime BIGINT NOT NULL DEFAULT 0,
  MODIFY readTime BIGINT NOT NULL DEFAULT 0,
  MODIFY msgBody TEXT NOT NULL,
  CONVERT TO CHARACTER SET utf8mb4;
-- ALTER CONVERT may adopt a default collation; keep source identifiers case-sensitive.
ALTER TABLE mailmessage MODIFY sourceKey VARCHAR(128) CHARACTER SET utf8mb4 COLLATE utf8mb4_bin DEFAULT NULL;
-- Only rows without a title are legacy rows. The historical deletion time is unknown: migration time is used.
UPDATE mailmessage SET
  readTime=CASE WHEN status=1 THEN IF(readTime>0,readTime,IF(sendTime>0,sendTime,UNIX_TIMESTAMP())) ELSE GREATEST(readTime,0) END,
  deleteTime=CASE WHEN status=2 AND deleteTime=0 THEN UNIX_TIMESTAMP() ELSE deleteTime END,
  deleteReason=CASE WHEN status=2 AND deleteReason=0 THEN 1 ELSE deleteReason END,
  title='历史邮件'
WHERE title='';
SET @mail_ddl=IF(EXISTS(SELECT 1 FROM information_schema.STATISTICS WHERE TABLE_SCHEMA=DATABASE() AND TABLE_NAME='mailmessage' AND INDEX_NAME='ix_mail_recipient_active'),'SELECT 1','ALTER TABLE mailmessage ADD INDEX ix_mail_recipient_active(toPlayerId,deleteTime,expireTime)');
PREPARE mail_stmt FROM @mail_ddl;
EXECUTE mail_stmt;
DEALLOCATE PREPARE mail_stmt;
SET @mail_ddl=IF(EXISTS(SELECT 1 FROM information_schema.STATISTICS WHERE TABLE_SCHEMA=DATABASE() AND TABLE_NAME='mailmessage' AND INDEX_NAME='ix_mail_expiry'),'SELECT 1','ALTER TABLE mailmessage ADD INDEX ix_mail_expiry(deleteTime,expireTime)');
PREPARE mail_stmt FROM @mail_ddl;
EXECUTE mail_stmt;
DEALLOCATE PREPARE mail_stmt;
SET @mail_ddl=IF(EXISTS(SELECT 1 FROM information_schema.STATISTICS WHERE TABLE_SCHEMA=DATABASE() AND TABLE_NAME='mailmessage' AND INDEX_NAME='uk_mail_source'),'SELECT 1','ALTER TABLE mailmessage ADD UNIQUE INDEX uk_mail_source(toPlayerId,sourceType,sourceKey)');
PREPARE mail_stmt FROM @mail_ddl;
EXECUTE mail_stmt;
DEALLOCATE PREPARE mail_stmt;

CREATE TABLE IF NOT EXISTS `mailattachment` (
  `mailId` bigint NOT NULL COMMENT '邮件ID',
  `sortOrder` int NOT NULL COMMENT '附件展示顺序，从1开始',
  `itemId` int NOT NULL COMMENT '物品配置ID',
  `quantity` bigint NOT NULL COMMENT '奖励数量',
  PRIMARY KEY (`mailId`,`sortOrder`)
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COMMENT='邮件附件快照';

-- Apply to the selected game database; never replaces or clears player_item.
CREATE TABLE IF NOT EXISTS `player_item_use_operation` (
  `player_id` bigint NOT NULL,
  `operation_id` char(32) CHARACTER SET ascii COLLATE ascii_bin NOT NULL,
  `item_id` int NOT NULL,
  `response_json` longtext NOT NULL,
  `item_changes_json` longtext NULL COMMENT '使用道具扣除快照（发奖前）',
  `created_at` datetime(6) NOT NULL,
  PRIMARY KEY (`player_id`,`operation_id`),
  KEY `idx_operation_created_at` (`created_at`)
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COMMENT='道具使用幂等结果';

CREATE TABLE IF NOT EXISTS `player_chapter_progress` (
  `player_id` bigint NOT NULL COMMENT '玩家ID',
  `stage_id` int NOT NULL COMMENT '普通或噩梦章节配置ID',
  `highest_wave` smallint unsigned NOT NULL DEFAULT 0 COMMENT '历史到达的最高波次',
  `cleared_at` datetime(6) NULL COMMENT '首次通关时间，NULL表示尚未通关',
  `updated_at` datetime(6) NOT NULL DEFAULT CURRENT_TIMESTAMP(6)
      ON UPDATE CURRENT_TIMESTAMP(6) COMMENT '最近进度更新时间',
  PRIMARY KEY (`player_id`,`stage_id`)
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COMMENT='玩家章节进度';

-- 回归按角色独立记录。首登只建立时间基线，未领完的回归不会被新登录覆盖。
CREATE TABLE IF NOT EXISTS `player_return` (
  `player_id` bigint NOT NULL COMMENT '角色ID',
  `version` int unsigned NOT NULL DEFAULT 0 COMMENT '回归版本，0为首次登录基线',
  `last_login_at` datetime(6) NOT NULL COMMENT '最近一次成功登录游戏服的时间（UTC）',
  `return_id` bigint NOT NULL DEFAULT 0 COMMENT '回归批次ID，0表示尚未触发',
  `return_at` datetime(6) NULL COMMENT '本轮回归触发时间（UTC）',
  `is_claimed` tinyint(1) NOT NULL DEFAULT 0 COMMENT '本轮奖励是否已领取',
  `reward_json` json NULL COMMENT '本轮配置快照，领取后同时保存操作ID及实际到账、溢出明细',
  `claimed_at` datetime(6) NULL COMMENT '本轮领奖时间（UTC）',
  PRIMARY KEY (`player_id`,`version`),
  CONSTRAINT `fk_player_return_player` FOREIGN KEY (`player_id`) REFERENCES `player` (`id`) ON DELETE CASCADE
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COMMENT='玩家回归及分版领奖记录';

-- 已有回归保留原批次及领取回执，从版本 1 开始。未触发的登录基线保留版本 0。
SET @return_ddl = (SELECT CASE
  WHEN COUNT(*) = 0 THEN 'ALTER TABLE player_return ADD COLUMN `version` INT UNSIGNED NOT NULL DEFAULT 0 COMMENT ''回归版本，0为首次登录基线'' AFTER player_id'
  WHEN MAX(column_type) NOT LIKE 'int%unsigned' OR MAX(is_nullable) <> 'NO'
    OR COALESCE(MAX(column_default),'') <> '0'
    THEN 'ALTER TABLE player_return MODIFY COLUMN `version` INT UNSIGNED NOT NULL DEFAULT 0 COMMENT ''回归版本，0为首次登录基线'' AFTER player_id'
  ELSE 'SELECT 1' END
  FROM information_schema.columns WHERE table_schema=DATABASE() AND table_name='player_return' AND column_name='version');
PREPARE return_stmt FROM @return_ddl;
EXECUTE return_stmt;
DEALLOCATE PREPARE return_stmt;

UPDATE `player_return` SET `version`=1 WHERE `version`=0 AND `return_id`>0;
SET @return_ddl = (SELECT CASE
  WHEN GROUP_CONCAT(column_name ORDER BY seq_in_index) = 'player_id,version' THEN 'SELECT 1'
  ELSE CONCAT('ALTER TABLE player_return ', IF(COUNT(*)>0,'DROP PRIMARY KEY, ',''),
    'ADD PRIMARY KEY (player_id,`version`), COMMENT=''玩家回归及分版领奖记录''') END
  FROM information_schema.statistics WHERE table_schema=DATABASE() AND table_name='player_return' AND index_name='PRIMARY');
PREPARE return_stmt FROM @return_ddl;
EXECUTE return_stmt;
DEALLOCATE PREPARE return_stmt;

-- 挂机按玩家累计。start_time 同时标识本轮领取周期，切换章节仅推进 settled_at。
CREATE TABLE IF NOT EXISTS `player_afk_state` (
  `player_id` bigint NOT NULL COMMENT '玩家ID',
  `stage_id` int NOT NULL COMMENT '当前计奖的普通主线章节',
  `start_time` datetime(6) NOT NULL COMMENT '解锁或上次成功领取时间（UTC）',
  `settled_at` datetime(6) NOT NULL COMMENT '已结算完整周期的截止时间（UTC）',
  `rewards_json` longtext NOT NULL COMMENT '按道具ID累计的待领奖励，随机碎片包尚未展开',
  `updated_at` datetime(6) NOT NULL DEFAULT CURRENT_TIMESTAMP(6)
      ON UPDATE CURRENT_TIMESTAMP(6) COMMENT '最近更新时间',
  PRIMARY KEY (`player_id`),
  CONSTRAINT `fk_player_afk_state_player` FOREIGN KEY (`player_id`) REFERENCES `player` (`id`) ON DELETE CASCADE
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COMMENT='玩家挂机累计状态';

CREATE TABLE IF NOT EXISTS `player_afk_claim_operation` (
  `id` bigint NOT NULL COMMENT '领取记录ID',
  `player_id` bigint NOT NULL COMMENT '玩家ID',
  `operation_id` char(32) CHARACTER SET ascii COLLATE ascii_bin NOT NULL COMMENT '客户端幂等操作ID',
  `stage_id` int NOT NULL COMMENT '领取时的挂机章节',
  `request_hash` char(64) CHARACTER SET ascii COLLATE ascii_bin NOT NULL COMMENT '领取周期请求参数哈希',
  `result_status` int NOT NULL COMMENT '领取结果码',
  `response_json` longtext NOT NULL COMMENT '包含随机碎片实际发放结果的响应快照',
  `created_at` datetime(6) NOT NULL COMMENT '操作创建时间',
  `completed_at` datetime(6) NOT NULL COMMENT '操作完成时间',
  `expires_at` datetime(6) NOT NULL COMMENT '操作记录过期时间',
  PRIMARY KEY (`id`),
  UNIQUE KEY `uk_afk_claim_operation` (`player_id`,`operation_id`),
  KEY `idx_operation_created_at` (`created_at`)
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COMMENT='挂机奖励领取幂等记录';

-- 旧关卡战斗数据沿用原战斗 ID 和幂等记录。若新旧表并存，不覆盖当前表。
SET @battle_ddl = IF(
  EXISTS (SELECT 1 FROM information_schema.tables WHERE table_schema=DATABASE() AND table_name='player_stage_battle')
  AND NOT EXISTS (SELECT 1 FROM information_schema.tables WHERE table_schema=DATABASE() AND table_name='player_battle'),
  'RENAME TABLE player_stage_battle TO player_battle', 'SELECT 1');
PREPARE battle_stmt FROM @battle_ddl;
EXECUTE battle_stmt;
DEALLOCATE PREPARE battle_stmt;
SET @battle_ddl = IF(
  EXISTS (SELECT 1 FROM information_schema.tables WHERE table_schema=DATABASE() AND table_name='player_stage_battle_operation')
  AND NOT EXISTS (SELECT 1 FROM information_schema.tables WHERE table_schema=DATABASE() AND table_name='player_battle_operation'),
  'RENAME TABLE player_stage_battle_operation TO player_battle_operation', 'SELECT 1');
PREPARE battle_stmt FROM @battle_ddl;
EXECUTE battle_stmt;
DEALLOCATE PREPARE battle_stmt;

CREATE TABLE IF NOT EXISTS `player_battle` (
  `battle_id` bigint NOT NULL COMMENT '服务端生成的战斗唯一ID',
  `player_id` bigint NOT NULL COMMENT '玩家ID',
  `battle_type` tinyint unsigned NOT NULL COMMENT '战斗类型：1章节，2爬塔',
  `season_id` int NOT NULL DEFAULT 0 COMMENT '赛季ID；非赛季玩法固定为0',
  `stage_id` int NOT NULL COMMENT '关卡配置ID',
  `status` tinyint unsigned NOT NULL DEFAULT 0 COMMENT '0进行中，1已结算，2已过期，3已取消',
  `battle_result` tinyint unsigned NOT NULL DEFAULT 0 COMMENT '0未结算，1通关，2失败',
  `highest_wave` smallint unsigned NOT NULL DEFAULT 0 COMMENT '本次战斗到达的最高波次',
  `stamina_item_id` int NOT NULL DEFAULT 10027 COMMENT '体力道具ID',
  `stamina_cost` int unsigned NOT NULL DEFAULT 0 COMMENT '开始战斗时实际扣除的体力快照',
  `item_changes_json` longtext NULL COMMENT '主线开战实际体力扣除快照',
  `reward_json` longtext NULL COMMENT '服务端实际发放的奖励快照',
  `started_at` datetime(6) NOT NULL DEFAULT CURRENT_TIMESTAMP(6) COMMENT '开始战斗时间',
  `settled_at` datetime(6) NULL COMMENT '结算完成时间',
  `expires_at` datetime(6) NOT NULL COMMENT '未结算战斗的过期时间',
  PRIMARY KEY (`battle_id`),
  KEY `idx_battle_player` (`player_id`,`battle_type`,`started_at`),
  KEY `idx_battle_expire` (`status`,`expires_at`),
  KEY `idx_retention_settled_at` (`settled_at`),
  KEY `idx_retention_started_at` (`started_at`),
  KEY `idx_battle_season` (`battle_type`,`season_id`,`player_id`)
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COMMENT='玩家通用战斗记录';

CREATE TABLE IF NOT EXISTS `player_battle_operation` (
  `id` bigint NOT NULL COMMENT '操作记录ID',
  `player_id` bigint NOT NULL COMMENT '玩家ID',
  `operation_id` char(32) CHARACTER SET ascii COLLATE ascii_bin NOT NULL COMMENT '客户端请求幂等ID',
  `operation_type` tinyint unsigned NOT NULL COMMENT '1开始战斗，2结算战斗',
  `battle_id` bigint NOT NULL DEFAULT 0 COMMENT '关联的战斗ID，开始操作完成前为0',
  `request_hash` char(64) CHARACTER SET ascii COLLATE ascii_bin NOT NULL COMMENT '请求参数哈希',
  `result_status` int NOT NULL DEFAULT -1 COMMENT '-1处理中，其他值为业务结果码',
  `response_json` longtext NOT NULL COMMENT '幂等响应快照',
  `created_at` datetime(6) NOT NULL COMMENT '操作创建时间',
  `completed_at` datetime(6) NOT NULL COMMENT '操作完成时间',
  `expires_at` datetime(6) NOT NULL COMMENT '幂等记录过期时间',
  PRIMARY KEY (`id`),
  UNIQUE KEY `uk_battle_operation` (`player_id`,`operation_id`),
  KEY `idx_battle_operation_battle` (`battle_id`),
  KEY `idx_battle_operation_expire` (`expires_at`),
  KEY `idx_operation_created_at` (`created_at`)
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COMMENT='通用战斗请求幂等操作';

-- 老版本只有章节战斗，按战斗类型 1 保存。新版本每次开战明确指定类型。
SET @battle_ddl = IF(EXISTS (
  SELECT 1 FROM information_schema.columns WHERE table_schema=DATABASE() AND table_name='player_battle' AND column_name='battle_type'),
  'SELECT 1','ALTER TABLE player_battle ADD COLUMN battle_type tinyint unsigned NOT NULL DEFAULT 1 COMMENT ''战斗类型：1章节，2爬塔'' AFTER player_id');
PREPARE battle_stmt FROM @battle_ddl;
EXECUTE battle_stmt;
DEALLOCATE PREPARE battle_stmt;
SET @battle_ddl = IF(EXISTS (
  SELECT 1 FROM information_schema.columns WHERE table_schema=DATABASE() AND table_name='player_battle' AND column_name='season_id'),
  'SELECT 1','ALTER TABLE player_battle ADD COLUMN season_id int NOT NULL DEFAULT 0 COMMENT ''赛季ID；非赛季玩法固定为0'' AFTER battle_type');
PREPARE battle_stmt FROM @battle_ddl;
EXECUTE battle_stmt;
DEALLOCATE PREPARE battle_stmt;
SET @battle_ddl = IF(EXISTS (
  SELECT 1 FROM information_schema.columns WHERE table_schema=DATABASE() AND table_name='player_battle' AND column_name='battle_type' AND column_default IS NOT NULL),
  'ALTER TABLE player_battle ALTER COLUMN battle_type DROP DEFAULT', 'SELECT 1');
PREPARE battle_stmt FROM @battle_ddl;
EXECUTE battle_stmt;
DEALLOCATE PREPARE battle_stmt;
SET @battle_ddl = IF(EXISTS (
  SELECT 1 FROM information_schema.statistics WHERE table_schema=DATABASE() AND table_name='player_battle' AND index_name='idx_stage_battle_player'),
  'ALTER TABLE player_battle DROP INDEX idx_stage_battle_player, RENAME INDEX idx_stage_battle_expire TO idx_battle_expire,
    ADD INDEX idx_battle_player(player_id,battle_type,started_at), ADD INDEX idx_battle_season(battle_type,season_id,player_id)',
  'SELECT 1');
PREPARE battle_stmt FROM @battle_ddl;
EXECUTE battle_stmt;
DEALLOCATE PREPARE battle_stmt;
SET @battle_ddl = IF(EXISTS (
  SELECT 1 FROM information_schema.statistics WHERE table_schema=DATABASE() AND table_name='player_battle_operation' AND index_name='uk_stage_battle_operation'),
  'ALTER TABLE player_battle_operation RENAME INDEX uk_stage_battle_operation TO uk_battle_operation,
    RENAME INDEX idx_stage_battle_operation_battle TO idx_battle_operation_battle, RENAME INDEX idx_stage_battle_operation_expire TO idx_battle_operation_expire',
  'SELECT 1');
PREPARE battle_stmt FROM @battle_ddl;
EXECUTE battle_stmt;
DEALLOCATE PREPARE battle_stmt;

CREATE TABLE IF NOT EXISTS `player_tower_progress` (
  `player_id` bigint NOT NULL COMMENT '玩家ID',
  `season_id` int NOT NULL COMMENT '爬塔赛季ID',
  `highest_floor` int NOT NULL DEFAULT 0 COMMENT '已通关的最高层，0表示尚未通关',
  `highest_floor_reached_at` datetime(6) NULL COMMENT '首次达到当前最高层的时间',
  `version` int NOT NULL DEFAULT 0 COMMENT '乐观锁版本号',
  `created_at` datetime(6) NOT NULL DEFAULT CURRENT_TIMESTAMP(6) COMMENT '记录创建时间',
  `updated_at` datetime(6) NOT NULL DEFAULT CURRENT_TIMESTAMP(6)
      ON UPDATE CURRENT_TIMESTAMP(6) COMMENT '最近进度更新时间',
  PRIMARY KEY (`player_id`,`season_id`),
  KEY `idx_tower_season_rank` (`season_id`,`highest_floor`,`highest_floor_reached_at`)
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COMMENT='玩家线性爬塔赛季进度';

CREATE TABLE IF NOT EXISTS `player_tower_season_transition` (
  `id` bigint NOT NULL COMMENT '继承记录ID',
  `player_id` bigint NOT NULL COMMENT '玩家ID',
  `source_season_id` int NULL COMMENT '来源赛季ID，无上一赛季时为空',
  `target_season_id` int NOT NULL COMMENT '目标赛季ID',
  `source_highest_floor` int NOT NULL DEFAULT 0 COMMENT '来源赛季冻结最高层',
  `inherited_floor` int NOT NULL DEFAULT 0 COMMENT '目标赛季继承层数',
  `reward_snapshot` longtext NULL COMMENT '按道具ID汇总的继承奖励JSON快照',
  `mail_status` tinyint NOT NULL DEFAULT 0 COMMENT '0无需邮件，1待发送，2已发送',
  `mail_id` bigint NULL COMMENT '继承奖励邮件ID',
  `created_at` datetime(6) NOT NULL DEFAULT CURRENT_TIMESTAMP(6) COMMENT '创建时间',
  `updated_at` datetime(6) NOT NULL DEFAULT CURRENT_TIMESTAMP(6)
      ON UPDATE CURRENT_TIMESTAMP(6) COMMENT '更新时间',
  PRIMARY KEY (`id`),
  UNIQUE KEY `uk_tower_transition_player_season` (`player_id`,`target_season_id`),
  KEY `idx_tower_transition_mail` (`mail_status`,`updated_at`)
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COMMENT='玩家爬塔赛季继承与邮件补偿记录';

CREATE TABLE IF NOT EXISTS `player_chapter_sweep_operation` (
  `id` bigint NOT NULL,
  `player_id` bigint NOT NULL,
  `operation_id` char(32) CHARACTER SET ascii COLLATE ascii_bin NOT NULL,
  `stage_id` int NOT NULL,
  `request_hash` char(64) CHARACTER SET ascii COLLATE ascii_bin NOT NULL,
  `result_status` int NOT NULL DEFAULT -1,
  `response_json` longtext NOT NULL,
  `item_changes_json` longtext NULL COMMENT '关卡扫荡券扣除快照（发奖前）',
  `created_at` datetime(6) NOT NULL,
  `completed_at` datetime(6) NOT NULL,
  `expires_at` datetime(6) NOT NULL,
  PRIMARY KEY (`id`),
  UNIQUE KEY `uk_chapter_sweep_operation` (`player_id`,`operation_id`),
  KEY `idx_chapter_sweep_expire` (`expires_at`),
  KEY `idx_operation_created_at` (`created_at`)
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COMMENT='章节扫荡幂等操作';

-- Shop runtime tables. MySQL 5.7 compatible and safe to re-run.
CREATE TABLE IF NOT EXISTS `player_shop_product_state` (
  `player_id` bigint NOT NULL COMMENT '玩家ID',
  `product_id` int NOT NULL COMMENT 'Shop配置ID',
  `period_start_utc` datetime(6) NULL COMMENT '当前限购周期起点（UTC）',
  `period_purchase_count` int unsigned NOT NULL DEFAULT 0 COMMENT '当前周期已购数量',
  `lifetime_purchase_count` bigint unsigned NOT NULL DEFAULT 0 COMMENT '终身已购数量',
  `last_purchase_at` datetime(6) NULL COMMENT '最后购买时间',
  `updated_at` datetime(6) NOT NULL DEFAULT CURRENT_TIMESTAMP(6) ON UPDATE CURRENT_TIMESTAMP(6) COMMENT '更新时间',
  PRIMARY KEY (`player_id`,`product_id`),
  KEY `idx_shop_product_state_product` (`product_id`)
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COMMENT='玩家商店商品限购状态';

CREATE TABLE IF NOT EXISTS `player_shop_purchase_operation` (
  `id` bigint NOT NULL COMMENT '操作记录ID',
  `player_id` bigint NOT NULL COMMENT '玩家ID',
  `operation_id` char(32) CHARACTER SET ascii COLLATE ascii_bin NOT NULL COMMENT '客户端请求幂等ID',
  `product_id` int NOT NULL COMMENT 'Shop配置ID',
  `purchase_count` int unsigned NOT NULL COMMENT '购买数量',
  `request_hash` char(64) CHARACTER SET ascii COLLATE ascii_bin NOT NULL COMMENT '请求参数哈希',
  `result_status` int NOT NULL DEFAULT -1 COMMENT '-1处理中，其他值为业务结果码',
  `purchase_id` bigint NOT NULL DEFAULT 0 COMMENT '成功后关联的购买流水ID',
  `response_json` longtext NOT NULL COMMENT '幂等响应快照',
  `created_at` datetime(6) NOT NULL COMMENT '操作创建时间',
  `completed_at` datetime(6) NULL COMMENT '操作完成时间',
  `expires_at` datetime(6) NOT NULL COMMENT '幂等记录过期时间',
  PRIMARY KEY (`id`),
  UNIQUE KEY `uk_shop_purchase_operation` (`player_id`,`operation_id`),
  KEY `idx_shop_purchase_operation_expire` (`expires_at`)
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COMMENT='商店购买请求幂等操作';

CREATE TABLE IF NOT EXISTS `player_shop_purchase_record` (
  `id` bigint NOT NULL COMMENT '购买流水ID',
  `player_id` bigint NOT NULL COMMENT '玩家ID',
  `operation_id` char(32) CHARACTER SET ascii COLLATE ascii_bin NOT NULL COMMENT '客户端请求幂等ID',
  `product_id` int NOT NULL COMMENT 'Shop配置ID',
  `purchase_count` int unsigned NOT NULL COMMENT '购买数量',
  `shop_type` tinyint unsigned NOT NULL COMMENT '购买时商店类型快照',
  `pay_type` tinyint unsigned NOT NULL COMMENT '购买时支付类型快照',
  `cost_item_id` int NOT NULL DEFAULT 0 COMMENT '消耗道具ID快照',
  `cost_quantity` bigint unsigned NOT NULL DEFAULT 0 COMMENT '实际消耗数量',
  `item_changes_json` longtext NULL COMMENT '购买扣费快照（发奖前）',
  `payment_order_id` bigint NOT NULL DEFAULT 0 COMMENT '充值订单ID，非充值商品为0',
  `reward_json` longtext NOT NULL COMMENT '实际发放奖励快照',
  `gem_instances_json` longtext NULL COMMENT '实际获得的宝石实例快照',
  `purchased_at` datetime(6) NOT NULL COMMENT '购买完成时间',
  PRIMARY KEY (`id`),
  UNIQUE KEY `uk_shop_purchase_record_operation` (`player_id`,`operation_id`),
  KEY `idx_retention_purchased_at` (`purchased_at`),
  KEY `idx_shop_purchase_record_player` (`player_id`,`purchased_at`),
  KEY `idx_shop_purchase_record_product` (`product_id`,`purchased_at`),
  KEY `idx_shop_purchase_record_payment` (`payment_order_id`)
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COMMENT='商店购买流水';

CREATE TABLE IF NOT EXISTS `shop_payment_order` (
  `id` bigint NOT NULL COMMENT '充值订单ID',
  `player_id` bigint NOT NULL COMMENT '玩家ID',
  `product_id` int NOT NULL COMMENT 'Shop配置ID',
  `payment_product_key` varchar(128) CHARACTER SET ascii COLLATE ascii_bin NOT NULL COMMENT '充值商品业务键',
  `channel` varchar(32) CHARACTER SET ascii COLLATE ascii_bin NOT NULL COMMENT '支付渠道',
  `external_product_id` varchar(128) CHARACTER SET ascii COLLATE ascii_bin NOT NULL COMMENT '渠道商品ID',
  `provider_order_id` varchar(128) CHARACTER SET ascii COLLATE ascii_bin NULL COMMENT '渠道订单号',
  `receipt_hash` char(64) CHARACTER SET ascii COLLATE ascii_bin NULL COMMENT '支付凭据哈希',
  `status` tinyint unsigned NOT NULL DEFAULT 0 COMMENT '0待支付1验签中2已支付3已发货4失败5退款',
  `amount_minor` bigint unsigned NOT NULL DEFAULT 0 COMMENT '支付金额最小货币单位',
  `currency_code` char(3) CHARACTER SET ascii COLLATE ascii_bin NOT NULL DEFAULT '' COMMENT 'ISO 4217货币代码',
  `reward_json` longtext NOT NULL COMMENT '订单奖励快照',
  `created_at` datetime(6) NOT NULL COMMENT '创建时间',
  `paid_at` datetime(6) NULL COMMENT '支付完成时间',
  `granted_at` datetime(6) NULL COMMENT '发货完成时间',
  `updated_at` datetime(6) NOT NULL DEFAULT CURRENT_TIMESTAMP(6) ON UPDATE CURRENT_TIMESTAMP(6) COMMENT '更新时间',
  PRIMARY KEY (`id`),
  UNIQUE KEY `uk_shop_payment_provider_order` (`channel`,`provider_order_id`),
  KEY `idx_shop_payment_player` (`player_id`,`created_at`),
  KEY `idx_shop_payment_status` (`status`,`updated_at`)
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COMMENT='商店充值订单';

CREATE TABLE IF NOT EXISTS `player_task_progress` (
  `player_id` bigint NOT NULL COMMENT '角色ID',
  `task_category` tinyint unsigned NOT NULL COMMENT '1主线，2成就，3每日，4每周，5活动',
  `period_id` bigint unsigned NOT NULL COMMENT '主线和成就为0，日周任务为周期起点Unix秒，活动为Activity.ID',
  `cycle_start_at` bigint unsigned NOT NULL DEFAULT 0 COMMENT '刷新周期起点Unix秒，固定期次为0，每日为北京时间当天零点，每周为北京时间周一零点',
  `task_id` int NOT NULL COMMENT 'Mission.ID',
  `progress` bigint unsigned NOT NULL DEFAULT 0 COMMENT '当前进度',
  `completed_at` datetime(6) NULL COMMENT '首次达标时间（UTC）',
  `updated_at` datetime(6) NOT NULL COMMENT '进度更新时间（UTC）',
  PRIMARY KEY (`player_id`,`task_category`,`period_id`,`cycle_start_at`,`task_id`)
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COMMENT='角色任务进度';

CREATE TABLE IF NOT EXISTS `player_task_reward_claim` (
  `player_id` bigint NOT NULL COMMENT '角色ID',
  `task_category` tinyint unsigned NOT NULL COMMENT '1主线，2成就，3每日，4每周，5活动',
  `period_id` bigint unsigned NOT NULL COMMENT '与任务进度使用相同的周期规则',
  `cycle_start_at` bigint unsigned NOT NULL DEFAULT 0 COMMENT '刷新周期起点Unix秒，固定期次为0，每日为北京时间当天零点，每周为北京时间周一零点',
  `reward_kind` tinyint unsigned NOT NULL COMMENT '1任务奖励，2旧版积分宝箱记录',
  `target_id` int NOT NULL COMMENT '新任务奖励对应Mission.ID，旧版积分宝箱对应SevenIntegral.ID',
  `reward_snapshot_json` longtext NOT NULL COMMENT '实际发放奖励快照，包含道具ID和发放数量',
  `operation_id` char(32) CHARACTER SET ascii COLLATE ascii_bin NULL COMMENT '可选的领取请求幂等ID',
  `claimed_at` datetime(6) NOT NULL COMMENT '领取成功时间（UTC）',
  PRIMARY KEY (`player_id`,`task_category`,`period_id`,`cycle_start_at`,`reward_kind`,`target_id`),
  KEY `idx_retention_claimed_at` (`claimed_at`),
  UNIQUE KEY `uk_player_task_claim_operation` (`player_id`,`operation_id`)
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COMMENT='角色任务和活动奖励领取记录';

CREATE TABLE IF NOT EXISTS `player_activity_point_reward_claim` (
  `player_id` bigint NOT NULL COMMENT '角色ID',
  `activity_type` tinyint unsigned NOT NULL COMMENT '活动类型，1七日活动',
  `activity_period_id` bigint unsigned NOT NULL COMMENT '活动期次ID，按配置行区分期次时使用Activity.ID',
  `cycle_start_at` bigint unsigned NOT NULL DEFAULT 0 COMMENT '刷新周期起点Unix秒，固定期次为0，每日为北京时间当天零点，每周为北京时间周一零点',
  `reward_id` int NOT NULL COMMENT '该期积分档位配置ID，七日活动对应SevenIntegral.ID',
  `point_item_id` int NOT NULL COMMENT '用于判断积分门槛的道具ID，七日活动对应SevenIntegral.ItemID',
  `required_points` bigint unsigned NOT NULL COMMENT '领取时的积分门槛，七日活动对应SevenIntegral.Integral',
  `reward_snapshot_json` longtext NOT NULL COMMENT '实际发放奖励快照，包含道具ID和发放数量',
  `operation_id` char(32) CHARACTER SET ascii COLLATE ascii_bin NULL COMMENT '可选的领取请求幂等ID',
  `claimed_at` datetime(6) NOT NULL COMMENT '领取成功时间（UTC）',
  PRIMARY KEY (`player_id`,`activity_type`,`activity_period_id`,`cycle_start_at`,`reward_id`),
  KEY `idx_retention_claimed_at` (`claimed_at`),
  UNIQUE KEY `uk_player_activity_point_reward_operation` (`player_id`,`operation_id`)
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COMMENT='角色活动积分达标奖励领取记录';

-- 为旧的任务、活跃度表补齐刷新周期和对应主键，保留原有进度与领奖记录。
SET @task_cycle_ddl = IF(
  EXISTS(SELECT 1 FROM information_schema.COLUMNS
    WHERE TABLE_SCHEMA=DATABASE() AND TABLE_NAME='player_task_progress' AND COLUMN_NAME='cycle_start_at'),
  'SELECT 1',
  'ALTER TABLE `player_task_progress` ADD COLUMN `cycle_start_at` bigint unsigned NOT NULL DEFAULT 0 COMMENT ''刷新周期起点Unix秒，固定期次为0，每日为北京时间当天零点，每周为北京时间周一零点'' AFTER `period_id`');
PREPARE task_cycle_stmt FROM @task_cycle_ddl;
EXECUTE task_cycle_stmt;
DEALLOCATE PREPARE task_cycle_stmt;

SET @task_cycle_ddl = IF(
  (SELECT GROUP_CONCAT(COLUMN_NAME ORDER BY SEQ_IN_INDEX SEPARATOR ',')
    FROM information_schema.STATISTICS
    WHERE TABLE_SCHEMA=DATABASE() AND TABLE_NAME='player_task_progress' AND INDEX_NAME='PRIMARY') = 'player_id,task_category,period_id,cycle_start_at,task_id',
  'SELECT 1',
  'ALTER TABLE `player_task_progress` DROP PRIMARY KEY, ADD PRIMARY KEY (`player_id`,`task_category`,`period_id`,`cycle_start_at`,`task_id`)');
PREPARE task_cycle_stmt FROM @task_cycle_ddl;
EXECUTE task_cycle_stmt;
DEALLOCATE PREPARE task_cycle_stmt;

SET @task_cycle_ddl = IF(
  EXISTS(SELECT 1 FROM information_schema.COLUMNS
    WHERE TABLE_SCHEMA=DATABASE() AND TABLE_NAME='player_task_reward_claim' AND COLUMN_NAME='cycle_start_at'),
  'SELECT 1',
  'ALTER TABLE `player_task_reward_claim` ADD COLUMN `cycle_start_at` bigint unsigned NOT NULL DEFAULT 0 COMMENT ''刷新周期起点Unix秒，固定期次为0，每日为北京时间当天零点，每周为北京时间周一零点'' AFTER `period_id`');
PREPARE task_cycle_stmt FROM @task_cycle_ddl;
EXECUTE task_cycle_stmt;
DEALLOCATE PREPARE task_cycle_stmt;

SET @task_cycle_ddl = IF(
  (SELECT GROUP_CONCAT(COLUMN_NAME ORDER BY SEQ_IN_INDEX SEPARATOR ',')
    FROM information_schema.STATISTICS
    WHERE TABLE_SCHEMA=DATABASE() AND TABLE_NAME='player_task_reward_claim' AND INDEX_NAME='PRIMARY') = 'player_id,task_category,period_id,cycle_start_at,reward_kind,target_id',
  'SELECT 1',
  'ALTER TABLE `player_task_reward_claim` DROP PRIMARY KEY, ADD PRIMARY KEY (`player_id`,`task_category`,`period_id`,`cycle_start_at`,`reward_kind`,`target_id`)');
PREPARE task_cycle_stmt FROM @task_cycle_ddl;
EXECUTE task_cycle_stmt;
DEALLOCATE PREPARE task_cycle_stmt;

SET @task_cycle_ddl = IF(
  EXISTS(SELECT 1 FROM information_schema.COLUMNS
    WHERE TABLE_SCHEMA=DATABASE() AND TABLE_NAME='player_activity_point_reward_claim' AND COLUMN_NAME='cycle_start_at'),
  'SELECT 1',
  'ALTER TABLE `player_activity_point_reward_claim` ADD COLUMN `cycle_start_at` bigint unsigned NOT NULL DEFAULT 0 COMMENT ''刷新周期起点Unix秒，固定期次为0，每日为北京时间当天零点，每周为北京时间周一零点'' AFTER `activity_period_id`');
PREPARE task_cycle_stmt FROM @task_cycle_ddl;
EXECUTE task_cycle_stmt;
DEALLOCATE PREPARE task_cycle_stmt;

SET @task_cycle_ddl = IF(
  (SELECT GROUP_CONCAT(COLUMN_NAME ORDER BY SEQ_IN_INDEX SEPARATOR ',')
    FROM information_schema.STATISTICS
    WHERE TABLE_SCHEMA=DATABASE() AND TABLE_NAME='player_activity_point_reward_claim' AND INDEX_NAME='PRIMARY') = 'player_id,activity_type,activity_period_id,cycle_start_at,reward_id',
  'SELECT 1',
  'ALTER TABLE `player_activity_point_reward_claim` DROP PRIMARY KEY, ADD PRIMARY KEY (`player_id`,`activity_type`,`activity_period_id`,`cycle_start_at`,`reward_id`)');
PREPARE task_cycle_stmt FROM @task_cycle_ddl;
EXECUTE task_cycle_stmt;
DEALLOCATE PREPARE task_cycle_stmt;

-- 旧版操作表可能缺少按创建时间清理所需的索引。
DROP PROCEDURE IF EXISTS sync_operation_time_index;
DELIMITER //
CREATE PROCEDURE sync_operation_time_index(IN operation_table VARCHAR(64))
BEGIN
  DECLARE parts INT;
  DECLARE correct_index INT;
  SELECT COUNT(*),COUNT(IF(column_name='created_at' AND non_unique=1 AND sub_part IS NULL,1,NULL))
    INTO parts,correct_index FROM information_schema.statistics
    WHERE table_schema=DATABASE() AND table_name=operation_table AND index_name='idx_operation_created_at';
  IF parts<>1 OR correct_index<>1 THEN
    SET @index_ddl=CONCAT('ALTER TABLE `',REPLACE(operation_table,'`','``'),'` ',
      IF(parts>0,'DROP INDEX idx_operation_created_at, ',''),
      'ADD INDEX idx_operation_created_at (created_at)');
    PREPARE index_stmt FROM @index_ddl;
    EXECUTE index_stmt;
    DEALLOCATE PREPARE index_stmt;
  END IF;
END//
DELIMITER ;
CALL sync_operation_time_index('player_battle_operation');
CALL sync_operation_time_index('player_chapter_sweep_operation');
CALL sync_operation_time_index('player_afk_claim_operation');
CALL sync_operation_time_index('player_item_use_operation');
CALL sync_operation_time_index('player_equipment_decompose_operation');
CALL sync_operation_time_index('player_gem_operation');
CALL sync_operation_time_index('player_skill_upgrade_operation');
CALL sync_operation_time_index('player_trap_operation');
CALL sync_operation_time_index('player_character_starup_operation');
CALL sync_operation_time_index('player_talent_operation');
DROP PROCEDURE IF EXISTS sync_operation_time_index;

-- Apply to the selected game database. NULL means no recorded item change.

SET @snapshot_ddl = (
  SELECT CASE
    WHEN COUNT(*) = 0 THEN 'SELECT 1'
    WHEN COUNT(CASE WHEN column_name='item_changes_json' THEN 1 END) = 0
      THEN 'ALTER TABLE `player_gem_operation` ADD COLUMN `item_changes_json` longtext NULL COMMENT ''合成消耗的宝石实例及词条快照'' AFTER `response_json`'
    WHEN COUNT(CASE WHEN column_name='item_changes_json' AND data_type='longtext'
                   AND is_nullable='YES' AND column_comment='合成消耗的宝石实例及词条快照' THEN 1 END) = 0
      THEN 'ALTER TABLE `player_gem_operation` MODIFY COLUMN `item_changes_json` longtext NULL COMMENT ''合成消耗的宝石实例及词条快照'' AFTER `response_json`'
    ELSE 'SELECT 1'
  END FROM information_schema.columns
  WHERE table_schema=DATABASE() AND table_name='player_gem_operation'
);
PREPARE snapshot_stmt FROM @snapshot_ddl;
EXECUTE snapshot_stmt;
DEALLOCATE PREPARE snapshot_stmt;

SET @snapshot_ddl = (
  SELECT CASE
    WHEN COUNT(*) = 0 THEN 'SELECT 1'
    WHEN COUNT(CASE WHEN column_name='item_changes_json' THEN 1 END) = 0
      THEN 'ALTER TABLE `player_sign_in_operation` ADD COLUMN `item_changes_json` longtext NULL COMMENT ''补签实际扣费快照（发奖前）'' AFTER `response_json`'
    WHEN COUNT(CASE WHEN column_name='item_changes_json' AND data_type='longtext'
                   AND is_nullable='YES' AND column_comment='补签实际扣费快照（发奖前）' THEN 1 END) = 0
      THEN 'ALTER TABLE `player_sign_in_operation` MODIFY COLUMN `item_changes_json` longtext NULL COMMENT ''补签实际扣费快照（发奖前）'' AFTER `response_json`'
    ELSE 'SELECT 1'
  END FROM information_schema.columns
  WHERE table_schema=DATABASE() AND table_name='player_sign_in_operation'
);
PREPARE snapshot_stmt FROM @snapshot_ddl;
EXECUTE snapshot_stmt;
DEALLOCATE PREPARE snapshot_stmt;

SET @snapshot_ddl = (
  SELECT CASE
    WHEN COUNT(*) = 0 THEN 'SELECT 1'
    WHEN COUNT(CASE WHEN column_name='item_changes_json' THEN 1 END) = 0
      THEN 'ALTER TABLE `player_talent_operation` ADD COLUMN `item_changes_json` longtext NULL COMMENT ''天赋点变动快照（负数扣除，正数返还）'' AFTER `response_json`'
    WHEN COUNT(CASE WHEN column_name='item_changes_json' AND data_type='longtext'
                   AND is_nullable='YES' AND column_comment='天赋点变动快照（负数扣除，正数返还）' THEN 1 END) = 0
      THEN 'ALTER TABLE `player_talent_operation` MODIFY COLUMN `item_changes_json` longtext NULL COMMENT ''天赋点变动快照（负数扣除，正数返还）'' AFTER `response_json`'
    ELSE 'SELECT 1'
  END FROM information_schema.columns
  WHERE table_schema=DATABASE() AND table_name='player_talent_operation'
);
PREPARE snapshot_stmt FROM @snapshot_ddl;
EXECUTE snapshot_stmt;
DEALLOCATE PREPARE snapshot_stmt;

-- Apply to the selected game database. NULL means no recorded item change.

SET @snapshot_ddl = (
  SELECT CASE
    WHEN COUNT(*) = 0 THEN 'SELECT 1'
    WHEN COUNT(CASE WHEN column_name='item_changes_json' THEN 1 END) = 0
      THEN 'ALTER TABLE `player_equipment_decompose_operation` ADD COLUMN `item_changes_json` longtext NULL COMMENT ''分解装备扣除快照（发奖前）'' AFTER `response_json`'
    WHEN COUNT(CASE WHEN column_name='item_changes_json' AND data_type='longtext'
                   AND is_nullable='YES' AND column_comment='分解装备扣除快照（发奖前）' THEN 1 END) = 0
      THEN 'ALTER TABLE `player_equipment_decompose_operation` MODIFY COLUMN `item_changes_json` longtext NULL COMMENT ''分解装备扣除快照（发奖前）'' AFTER `response_json`'
    ELSE 'SELECT 1'
  END FROM information_schema.columns
  WHERE table_schema=DATABASE() AND table_name='player_equipment_decompose_operation'
);
PREPARE snapshot_stmt FROM @snapshot_ddl;
EXECUTE snapshot_stmt;
DEALLOCATE PREPARE snapshot_stmt;

SET @snapshot_ddl = (
  SELECT CASE
    WHEN COUNT(*) = 0 THEN 'SELECT 1'
    WHEN COUNT(CASE WHEN column_name='item_changes_json' THEN 1 END) = 0
      THEN 'ALTER TABLE `player_item_use_operation` ADD COLUMN `item_changes_json` longtext NULL COMMENT ''使用道具扣除快照（发奖前）'' AFTER `response_json`'
    WHEN COUNT(CASE WHEN column_name='item_changes_json' AND data_type='longtext'
                   AND is_nullable='YES' AND column_comment='使用道具扣除快照（发奖前）' THEN 1 END) = 0
      THEN 'ALTER TABLE `player_item_use_operation` MODIFY COLUMN `item_changes_json` longtext NULL COMMENT ''使用道具扣除快照（发奖前）'' AFTER `response_json`'
    ELSE 'SELECT 1'
  END FROM information_schema.columns
  WHERE table_schema=DATABASE() AND table_name='player_item_use_operation'
);
PREPARE snapshot_stmt FROM @snapshot_ddl;
EXECUTE snapshot_stmt;
DEALLOCATE PREPARE snapshot_stmt;

SET @snapshot_ddl = (
  SELECT CASE
    WHEN COUNT(*) = 0 THEN 'SELECT 1'
    WHEN COUNT(CASE WHEN column_name='item_changes_json' THEN 1 END) = 0
      THEN 'ALTER TABLE `player_chapter_sweep_operation` ADD COLUMN `item_changes_json` longtext NULL COMMENT ''关卡扫荡券扣除快照（发奖前）'' AFTER `response_json`'
    WHEN COUNT(CASE WHEN column_name='item_changes_json' AND data_type='longtext'
                   AND is_nullable='YES' AND column_comment='关卡扫荡券扣除快照（发奖前）' THEN 1 END) = 0
      THEN 'ALTER TABLE `player_chapter_sweep_operation` MODIFY COLUMN `item_changes_json` longtext NULL COMMENT ''关卡扫荡券扣除快照（发奖前）'' AFTER `response_json`'
    ELSE 'SELECT 1'
  END FROM information_schema.columns
  WHERE table_schema=DATABASE() AND table_name='player_chapter_sweep_operation'
);
PREPARE snapshot_stmt FROM @snapshot_ddl;
EXECUTE snapshot_stmt;
DEALLOCATE PREPARE snapshot_stmt;

-- Select the game database before running. Existing history has no inferred balances.

SET @snapshot_ddl = (
  SELECT CASE
    WHEN COUNT(*) = 0 THEN 'SELECT 1'
    WHEN COUNT(CASE WHEN column_name='item_changes_json' THEN 1 END) = 0
      THEN 'ALTER TABLE `player_battle` ADD COLUMN `item_changes_json` longtext NULL COMMENT ''主线开战实际体力扣除快照'' AFTER `stamina_cost`'
    WHEN COUNT(CASE WHEN column_name='item_changes_json' AND data_type='longtext'
                   AND is_nullable='YES' AND column_comment='主线开战实际体力扣除快照' THEN 1 END) = 0
      THEN 'ALTER TABLE `player_battle` MODIFY COLUMN `item_changes_json` longtext NULL COMMENT ''主线开战实际体力扣除快照'' AFTER `stamina_cost`'
    ELSE 'SELECT 1'
  END FROM information_schema.columns
  WHERE table_schema=DATABASE() AND table_name='player_battle'
);
PREPARE snapshot_stmt FROM @snapshot_ddl;
EXECUTE snapshot_stmt;
DEALLOCATE PREPARE snapshot_stmt;

SET @snapshot_ddl = (
  SELECT CASE
    WHEN COUNT(*) = 0 THEN 'SELECT 1'
    WHEN COUNT(CASE WHEN column_name='item_changes_json' THEN 1 END) = 0
      THEN 'ALTER TABLE `player_shop_purchase_record` ADD COLUMN `item_changes_json` longtext NULL COMMENT ''购买扣费快照（发奖前）'' AFTER `cost_quantity`'
    WHEN COUNT(CASE WHEN column_name='item_changes_json' AND data_type='longtext'
                   AND is_nullable='YES' AND column_comment='购买扣费快照（发奖前）' THEN 1 END) = 0
      THEN 'ALTER TABLE `player_shop_purchase_record` MODIFY COLUMN `item_changes_json` longtext NULL COMMENT ''购买扣费快照（发奖前）'' AFTER `cost_quantity`'
    ELSE 'SELECT 1'
  END FROM information_schema.columns
  WHERE table_schema=DATABASE() AND table_name='player_shop_purchase_record'
);
PREPARE snapshot_stmt FROM @snapshot_ddl;
EXECUTE snapshot_stmt;
DEALLOCATE PREPARE snapshot_stmt;

SET @snapshot_ddl = (
  SELECT CASE
    WHEN COUNT(*) = 0 THEN 'SELECT 1'
    WHEN COUNT(CASE WHEN column_name='gem_instances_json' THEN 1 END) = 0
      THEN 'ALTER TABLE `player_shop_purchase_record` ADD COLUMN `gem_instances_json` longtext NULL COMMENT ''实际获得的宝石实例快照'' AFTER `reward_json`'
    WHEN COUNT(CASE WHEN column_name='gem_instances_json' AND data_type='longtext'
                   AND is_nullable='YES' AND column_comment='实际获得的宝石实例快照' THEN 1 END) = 0
      THEN 'ALTER TABLE `player_shop_purchase_record` MODIFY COLUMN `gem_instances_json` longtext NULL COMMENT ''实际获得的宝石实例快照'' AFTER `reward_json`'
    ELSE 'SELECT 1'
  END FROM information_schema.columns
  WHERE table_schema=DATABASE() AND table_name='player_shop_purchase_record'
);
PREPARE snapshot_stmt FROM @snapshot_ddl;
EXECUTE snapshot_stmt;
DEALLOCATE PREPARE snapshot_stmt;

SET @snapshot_ddl = (
  SELECT CASE
    WHEN COUNT(*) = 0 THEN 'SELECT 1'
    WHEN COUNT(CASE WHEN column_name='item_changes_json' THEN 1 END) = 0
      THEN 'ALTER TABLE `player_skill_upgrade_operation` ADD COLUMN `item_changes_json` longtext NULL COMMENT ''技能升级实际材料扣除快照'' AFTER `cost_snapshot_json`'
    WHEN COUNT(CASE WHEN column_name='item_changes_json' AND data_type='longtext'
                   AND is_nullable='YES' AND column_comment='技能升级实际材料扣除快照' THEN 1 END) = 0
      THEN 'ALTER TABLE `player_skill_upgrade_operation` MODIFY COLUMN `item_changes_json` longtext NULL COMMENT ''技能升级实际材料扣除快照'' AFTER `cost_snapshot_json`'
    ELSE 'SELECT 1'
  END FROM information_schema.columns
  WHERE table_schema=DATABASE() AND table_name='player_skill_upgrade_operation'
);
PREPARE snapshot_stmt FROM @snapshot_ddl;
EXECUTE snapshot_stmt;
DEALLOCATE PREPARE snapshot_stmt;

SET @snapshot_ddl = (
  SELECT CASE
    WHEN COUNT(*) = 0 THEN 'SELECT 1'
    WHEN COUNT(CASE WHEN column_name='item_changes_json' THEN 1 END) = 0
      THEN 'ALTER TABLE `player_trap_operation` ADD COLUMN `item_changes_json` longtext NULL COMMENT ''陷阱解锁或升级实际材料扣除快照'' AFTER `cost_snapshot_json`'
    WHEN COUNT(CASE WHEN column_name='item_changes_json' AND data_type='longtext'
                   AND is_nullable='YES' AND column_comment='陷阱解锁或升级实际材料扣除快照' THEN 1 END) = 0
      THEN 'ALTER TABLE `player_trap_operation` MODIFY COLUMN `item_changes_json` longtext NULL COMMENT ''陷阱解锁或升级实际材料扣除快照'' AFTER `cost_snapshot_json`'
    ELSE 'SELECT 1'
  END FROM information_schema.columns
  WHERE table_schema=DATABASE() AND table_name='player_trap_operation'
);
PREPARE snapshot_stmt FROM @snapshot_ddl;
EXECUTE snapshot_stmt;
DEALLOCATE PREPARE snapshot_stmt;

-- 请暂停旧版服务写入后执行。历史快照按玩家 ID 分批复制，核对通过后才删除旧列。
CREATE TABLE IF NOT EXISTS `player_initial_items_snapshot` (
  `player_id` bigint NOT NULL COMMENT '玩家ID',
  `initial_items_json` longtext NOT NULL COMMENT '创建角色时的普通道具及宝石实例快照',
  `create_time` bigint NOT NULL COMMENT '创建角色Unix秒时间戳，0表示未知',
  PRIMARY KEY (`player_id`),
  KEY `idx_create_time` (`create_time`)
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 ROW_FORMAT=DYNAMIC COMMENT='玩家初始物品快照';

DROP PROCEDURE IF EXISTS migrate_player_initial_items_snapshot;
DELIMITER //
CREATE PROCEDURE migrate_player_initial_items_snapshot()
BEGIN
  DECLARE first_id BIGINT;
  DECLARE last_id BIGINT;

  IF (SELECT COUNT(*) FROM information_schema.columns
      WHERE table_schema=DATABASE() AND table_name='player_initial_items_snapshot'
        AND is_nullable='NO' AND column_default IS NULL AND (
          (column_name IN ('player_id','create_time') AND data_type='bigint' AND column_type NOT LIKE '%unsigned%')
          OR (column_name='initial_items_json' AND data_type='longtext' AND character_set_name='utf8mb4')
        )) <> 3 THEN
    ALTER TABLE player_initial_items_snapshot
      MODIFY player_id BIGINT NOT NULL COMMENT '玩家ID',
      MODIFY initial_items_json LONGTEXT CHARACTER SET utf8mb4 NOT NULL COMMENT '创建角色时的普通道具及宝石实例快照',
      MODIFY create_time BIGINT NOT NULL COMMENT '创建角色Unix秒时间戳，0表示未知';
  END IF;

  IF NOT EXISTS (
    SELECT 1 FROM information_schema.statistics
    WHERE table_schema=DATABASE() AND table_name='player_initial_items_snapshot' AND index_name='PRIMARY'
    GROUP BY index_name HAVING COUNT(*)=1 AND MAX(column_name)='player_id'
  ) THEN
    IF EXISTS (SELECT 1 FROM information_schema.statistics WHERE table_schema=DATABASE()
               AND table_name='player_initial_items_snapshot' AND index_name='PRIMARY') THEN
      ALTER TABLE player_initial_items_snapshot DROP PRIMARY KEY, ADD PRIMARY KEY (player_id);
    ELSE
      ALTER TABLE player_initial_items_snapshot ADD PRIMARY KEY (player_id);
    END IF;
  END IF;

  IF NOT EXISTS (
    SELECT 1 FROM information_schema.statistics
    WHERE table_schema=DATABASE() AND table_name='player_initial_items_snapshot' AND index_name='idx_create_time'
    GROUP BY index_name HAVING COUNT(*)=1 AND MAX(column_name)='create_time' AND MAX(non_unique)=1
  ) THEN
    IF EXISTS (SELECT 1 FROM information_schema.statistics WHERE table_schema=DATABASE()
               AND table_name='player_initial_items_snapshot' AND index_name='idx_create_time') THEN
      ALTER TABLE player_initial_items_snapshot DROP INDEX idx_create_time;
    END IF;
    ALTER TABLE player_initial_items_snapshot ADD INDEX idx_create_time (create_time);
  END IF;

  IF EXISTS (SELECT 1 FROM information_schema.columns WHERE table_schema=DATABASE()
             AND table_name='player' AND column_name='initial_items_json') THEN
    SELECT MIN(id) INTO first_id FROM player;
    WHILE first_id IS NOT NULL DO
      SELECT MAX(id) INTO last_id FROM (
        SELECT id FROM player WHERE id >= first_id ORDER BY id LIMIT 1000
      ) AS batch_ids;

      INSERT INTO player_initial_items_snapshot (player_id, initial_items_json, create_time)
      SELECT p.id, p.initial_items_json, p.createTime
      FROM player p LEFT JOIN player_initial_items_snapshot s ON s.player_id=p.id
      WHERE p.id BETWEEN first_id AND last_id AND p.initial_items_json IS NOT NULL AND s.player_id IS NULL;

      SELECT MIN(id) INTO first_id FROM player WHERE id > last_id;
    END WHILE;

    IF EXISTS (
      SELECT 1 FROM player p LEFT JOIN player_initial_items_snapshot s ON s.player_id=p.id
      WHERE p.initial_items_json IS NOT NULL AND
        (s.player_id IS NULL OR NOT (s.create_time <=> p.createTime)
         OR NOT (CAST(s.initial_items_json AS BINARY) <=> CAST(p.initial_items_json AS BINARY)))
    ) THEN
      SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT='Initial inventory snapshot mismatch. Original player column retained.';
    END IF;
    ALTER TABLE player DROP COLUMN initial_items_json;
  END IF;
END//
DELIMITER ;
CALL migrate_player_initial_items_snapshot();
DROP PROCEDURE IF EXISTS migrate_player_initial_items_snapshot;

SET @snapshot_ddl = (
  SELECT CASE
    WHEN COUNT(*) = 0 THEN 'SELECT 1'
    WHEN COUNT(CASE WHEN column_name='claim_snapshot_json' THEN 1 END) = 0
      THEN 'ALTER TABLE `mailmessage` ADD COLUMN `claim_snapshot_json` longtext NULL COMMENT ''逐次领取的实际奖励、宝石实例与溢出明细'' AFTER `claimTime`'
    WHEN COUNT(CASE WHEN column_name='claim_snapshot_json' AND data_type='longtext'
                   AND is_nullable='YES' AND column_comment='逐次领取的实际奖励、宝石实例与溢出明细' THEN 1 END) = 0
      THEN 'ALTER TABLE `mailmessage` MODIFY COLUMN `claim_snapshot_json` longtext NULL COMMENT ''逐次领取的实际奖励、宝石实例与溢出明细'' AFTER `claimTime`'
    ELSE 'SELECT 1'
  END FROM information_schema.columns
  WHERE table_schema=DATABASE() AND table_name='mailmessage'
);
PREPARE snapshot_stmt FROM @snapshot_ddl;
EXECUTE snapshot_stmt;
DEALLOCATE PREPARE snapshot_stmt;

CREATE TABLE IF NOT EXISTS `player_item_recovery_record` (
  `id` bigint NOT NULL AUTO_INCREMENT,
  `player_id` bigint NOT NULL COMMENT '玩家ID',
  `recovery_type` tinyint NOT NULL COMMENT '1自然恢复 2每日补充 3每日清零 4每周清零 5每月清零',
  `item_changes_json` longtext NOT NULL COMMENT '同类结算的实际道具变化快照',
  `created_at` datetime(6) NOT NULL COMMENT '实际结算时间 UTC',
  PRIMARY KEY (`id`),
  KEY `idx_retention_created_at` (`created_at`),
  KEY `idx_recovery_player_time` (`player_id`,`created_at`,`id`)
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COMMENT='道具恢复及周期重置记录';

-- Time indexes for bounded resource history cleanup. No player records are removed by this migration.
SET @retention_ddl = (
  SELECT CASE
    WHEN COUNT(*)=1 AND MAX(column_name)='created_at' AND MAX(non_unique)=1 THEN 'SELECT 1'
    ELSE CONCAT('ALTER TABLE `player_item_recovery_record` ', IF(COUNT(*)>0,'DROP INDEX `idx_retention_created_at`, ',''),
                'ADD INDEX `idx_retention_created_at` (`created_at`), ALGORITHM=INPLACE, LOCK=NONE')
  END FROM information_schema.statistics
  WHERE table_schema=DATABASE() AND table_name='player_item_recovery_record' AND index_name='idx_retention_created_at'
);
PREPARE retention_stmt FROM @retention_ddl;
EXECUTE retention_stmt;
DEALLOCATE PREPARE retention_stmt;

SET @retention_ddl = (
  SELECT CASE
    WHEN COUNT(*)=1 AND MAX(column_name)='created_at' AND MAX(non_unique)=1 THEN 'SELECT 1'
    ELSE CONCAT('ALTER TABLE `player_sign_in_operation` ', IF(COUNT(*)>0,'DROP INDEX `idx_retention_created_at`, ',''),
                'ADD INDEX `idx_retention_created_at` (`created_at`), ALGORITHM=INPLACE, LOCK=NONE')
  END FROM information_schema.statistics
  WHERE table_schema=DATABASE() AND table_name='player_sign_in_operation' AND index_name='idx_retention_created_at'
);
PREPARE retention_stmt FROM @retention_ddl;
EXECUTE retention_stmt;
DEALLOCATE PREPARE retention_stmt;

SET @retention_ddl = (
  SELECT CASE
    WHEN COUNT(*)=1 AND MAX(column_name)='created_at' AND MAX(non_unique)=1 THEN 'SELECT 1'
    ELSE CONCAT('ALTER TABLE `player_gacha_record` ', IF(COUNT(*)>0,'DROP INDEX `idx_retention_created_at`, ',''),
                'ADD INDEX `idx_retention_created_at` (`created_at`), ALGORITHM=INPLACE, LOCK=NONE')
  END FROM information_schema.statistics
  WHERE table_schema=DATABASE() AND table_name='player_gacha_record' AND index_name='idx_retention_created_at'
);
PREPARE retention_stmt FROM @retention_ddl;
EXECUTE retention_stmt;
DEALLOCATE PREPARE retention_stmt;

SET @retention_ddl = (
  SELECT CASE
    WHEN COUNT(*)=1 AND MAX(column_name)='purchased_at' AND MAX(non_unique)=1 THEN 'SELECT 1'
    ELSE CONCAT('ALTER TABLE `player_shop_purchase_record` ', IF(COUNT(*)>0,'DROP INDEX `idx_retention_purchased_at`, ',''),
                'ADD INDEX `idx_retention_purchased_at` (`purchased_at`), ALGORITHM=INPLACE, LOCK=NONE')
  END FROM information_schema.statistics
  WHERE table_schema=DATABASE() AND table_name='player_shop_purchase_record' AND index_name='idx_retention_purchased_at'
);
PREPARE retention_stmt FROM @retention_ddl;
EXECUTE retention_stmt;
DEALLOCATE PREPARE retention_stmt;

SET @retention_ddl = (
  SELECT CASE
    WHEN COUNT(*)=1 AND MAX(column_name)='settled_at' AND MAX(non_unique)=1 THEN 'SELECT 1'
    ELSE CONCAT('ALTER TABLE `player_battle` ', IF(COUNT(*)>0,'DROP INDEX `idx_retention_settled_at`, ',''),
                'ADD INDEX `idx_retention_settled_at` (`settled_at`), ALGORITHM=INPLACE, LOCK=NONE')
  END FROM information_schema.statistics
  WHERE table_schema=DATABASE() AND table_name='player_battle' AND index_name='idx_retention_settled_at'
);
PREPARE retention_stmt FROM @retention_ddl;
EXECUTE retention_stmt;
DEALLOCATE PREPARE retention_stmt;

SET @retention_ddl = (
  SELECT CASE
    WHEN COUNT(*)=1 AND MAX(column_name)='started_at' AND MAX(non_unique)=1 THEN 'SELECT 1'
    ELSE CONCAT('ALTER TABLE `player_battle` ', IF(COUNT(*)>0,'DROP INDEX `idx_retention_started_at`, ',''),
                'ADD INDEX `idx_retention_started_at` (`started_at`), ALGORITHM=INPLACE, LOCK=NONE')
  END FROM information_schema.statistics
  WHERE table_schema=DATABASE() AND table_name='player_battle' AND index_name='idx_retention_started_at'
);
PREPARE retention_stmt FROM @retention_ddl;
EXECUTE retention_stmt;
DEALLOCATE PREPARE retention_stmt;

SET @retention_ddl = (
  SELECT CASE
    WHEN COUNT(*)=1 AND MAX(column_name)='createTime' AND MAX(non_unique)=1 THEN 'SELECT 1'
    ELSE CONCAT('ALTER TABLE `player` ', IF(COUNT(*)>0,'DROP INDEX `idx_retention_createTime`, ',''),
                'ADD INDEX `idx_retention_createTime` (`createTime`), ALGORITHM=INPLACE, LOCK=NONE')
  END FROM information_schema.statistics
  WHERE table_schema=DATABASE() AND table_name='player' AND index_name='idx_retention_createTime'
);
PREPARE retention_stmt FROM @retention_ddl;
EXECUTE retention_stmt;
DEALLOCATE PREPARE retention_stmt;

SET @retention_ddl = (
  SELECT CASE
    WHEN COUNT(*)=1 AND MAX(column_name)='created_at' AND MAX(non_unique)=1 THEN 'SELECT 1'
    ELSE CONCAT('ALTER TABLE `player_sign_in_record` ', IF(COUNT(*)>0,'DROP INDEX `idx_retention_created_at`, ',''),
                'ADD INDEX `idx_retention_created_at` (`created_at`), ALGORITHM=INPLACE, LOCK=NONE')
  END FROM information_schema.statistics
  WHERE table_schema=DATABASE() AND table_name='player_sign_in_record' AND index_name='idx_retention_created_at'
);
PREPARE retention_stmt FROM @retention_ddl;
EXECUTE retention_stmt;
DEALLOCATE PREPARE retention_stmt;

SET @retention_ddl = (
  SELECT CASE
    WHEN COUNT(*)=1 AND MAX(column_name)='claimed_at' AND MAX(non_unique)=1 THEN 'SELECT 1'
    ELSE CONCAT('ALTER TABLE `player_task_reward_claim` ', IF(COUNT(*)>0,'DROP INDEX `idx_retention_claimed_at`, ',''),
                'ADD INDEX `idx_retention_claimed_at` (`claimed_at`), ALGORITHM=INPLACE, LOCK=NONE')
  END FROM information_schema.statistics
  WHERE table_schema=DATABASE() AND table_name='player_task_reward_claim' AND index_name='idx_retention_claimed_at'
);
PREPARE retention_stmt FROM @retention_ddl;
EXECUTE retention_stmt;
DEALLOCATE PREPARE retention_stmt;

SET @retention_ddl = (
  SELECT CASE
    WHEN COUNT(*)=1 AND MAX(column_name)='claimed_at' AND MAX(non_unique)=1 THEN 'SELECT 1'
    ELSE CONCAT('ALTER TABLE `player_activity_point_reward_claim` ', IF(COUNT(*)>0,'DROP INDEX `idx_retention_claimed_at`, ',''),
                'ADD INDEX `idx_retention_claimed_at` (`claimed_at`), ALGORITHM=INPLACE, LOCK=NONE')
  END FROM information_schema.statistics
  WHERE table_schema=DATABASE() AND table_name='player_activity_point_reward_claim' AND index_name='idx_retention_claimed_at'
);
PREPARE retention_stmt FROM @retention_ddl;
EXECUTE retention_stmt;
DEALLOCATE PREPARE retention_stmt;

SET @retention_ddl = (
  SELECT CASE
    WHEN COUNT(*)=1 AND MAX(column_name)='claimTime' AND MAX(non_unique)=1 THEN 'SELECT 1'
    ELSE CONCAT('ALTER TABLE `mailmessage` ', IF(COUNT(*)>0,'DROP INDEX `idx_retention_claimTime`, ',''),
                'ADD INDEX `idx_retention_claimTime` (`claimTime`), ALGORITHM=INPLACE, LOCK=NONE')
  END FROM information_schema.statistics
  WHERE table_schema=DATABASE() AND table_name='mailmessage' AND index_name='idx_retention_claimTime'
);
PREPARE retention_stmt FROM @retention_ddl;
EXECUTE retention_stmt;
DEALLOCATE PREPARE retention_stmt;

-- Unified mailbox, MySQL 5.7+
SET @mail_ddl=IF(EXISTS(SELECT 1 FROM information_schema.columns WHERE table_schema=DATABASE() AND table_name='mailmessage' AND column_name='targetType'),'SELECT 1','ALTER TABLE mailmessage ADD COLUMN targetType tinyint NOT NULL DEFAULT 1 COMMENT ''1个人 2区服 3全服''');
PREPARE mail_upgrade FROM @mail_ddl; EXECUTE mail_upgrade; DEALLOCATE PREPARE mail_upgrade;
SET @mail_ddl=IF(EXISTS(SELECT 1 FROM information_schema.columns WHERE table_schema=DATABASE() AND table_name='mailmessage' AND column_name='serverId'),'SELECT 1','ALTER TABLE mailmessage ADD COLUMN serverId int NOT NULL DEFAULT 0 COMMENT ''投递区服''');
PREPARE mail_upgrade FROM @mail_ddl; EXECUTE mail_upgrade; DEALLOCATE PREPARE mail_upgrade;
SET @mail_ddl=IF(EXISTS(SELECT 1 FROM information_schema.columns WHERE table_schema=DATABASE() AND table_name='mailmessage' AND column_name='registerBefore'),'SELECT 1','ALTER TABLE mailmessage ADD COLUMN registerBefore bigint NOT NULL DEFAULT 0 COMMENT ''创建角色截止秒，0不限''');
PREPARE mail_upgrade FROM @mail_ddl; EXECUTE mail_upgrade; DEALLOCATE PREPARE mail_upgrade;
SET @mail_ddl=IF(EXISTS(SELECT 1 FROM information_schema.columns WHERE table_schema=DATABASE() AND table_name='mailmessage' AND column_name='revokedAt'),'SELECT 1','ALTER TABLE mailmessage ADD COLUMN revokedAt bigint NOT NULL DEFAULT 0 COMMENT ''撤回时间''');
PREPARE mail_upgrade FROM @mail_ddl; EXECUTE mail_upgrade; DEALLOCATE PREPARE mail_upgrade;
SET @mail_ddl=IF(EXISTS(SELECT 1 FROM information_schema.columns WHERE table_schema=DATABASE() AND table_name='mailmessage' AND column_name='operatorName'),'SELECT 1','ALTER TABLE mailmessage ADD COLUMN operatorName varchar(128) NOT NULL DEFAULT '''' COMMENT ''发布管理员''');
PREPARE mail_upgrade FROM @mail_ddl; EXECUTE mail_upgrade; DEALLOCATE PREPARE mail_upgrade;
SET @mail_ddl=IF(EXISTS(SELECT 1 FROM information_schema.columns WHERE table_schema=DATABASE() AND table_name='mailmessage' AND column_name='revokedBy'),'SELECT 1','ALTER TABLE mailmessage ADD COLUMN revokedBy varchar(128) NOT NULL DEFAULT '''' COMMENT ''撤回管理员''');
PREPARE mail_upgrade FROM @mail_ddl; EXECUTE mail_upgrade; DEALLOCATE PREPARE mail_upgrade;
SET @mail_ddl=IF(EXISTS(SELECT 1 FROM information_schema.columns WHERE table_schema=DATABASE() AND table_name='mailmessage' AND column_name='requestHash'),'SELECT 1','ALTER TABLE mailmessage ADD COLUMN requestHash char(64) DEFAULT NULL COMMENT ''发布参数摘要''');
PREPARE mail_upgrade FROM @mail_ddl; EXECUTE mail_upgrade; DEALLOCATE PREPARE mail_upgrade;
SET @mail_ddl=IF(EXISTS(SELECT 1 FROM information_schema.statistics WHERE table_schema=DATABASE() AND table_name='mailmessage' AND index_name='ix_mail_public'),'SELECT 1','ALTER TABLE mailmessage ADD INDEX ix_mail_public(targetType,serverId,revokedAt,expireTime,sendTime)');
PREPARE mail_upgrade FROM @mail_ddl; EXECUTE mail_upgrade; DEALLOCATE PREPARE mail_upgrade;
SET @mail_ddl=IF(EXISTS(SELECT 1 FROM information_schema.statistics WHERE table_schema=DATABASE() AND table_name='mailmessage' AND index_name='ix_mail_admin'),'SELECT 1','ALTER TABLE mailmessage ADD INDEX ix_mail_admin(sourceType,serverId,id)');
PREPARE mail_upgrade FROM @mail_ddl; EXECUTE mail_upgrade; DEALLOCATE PREPARE mail_upgrade;
SET @mail_ddl=IF(EXISTS(SELECT 1 FROM information_schema.columns WHERE table_schema=DATABASE() AND table_name='mailmessage' AND column_name='operationId'),'SELECT 1','ALTER TABLE mailmessage ADD COLUMN operationId char(32) DEFAULT NULL COMMENT ''管理操作编号''');
PREPARE mail_upgrade FROM @mail_ddl; EXECUTE mail_upgrade; DEALLOCATE PREPARE mail_upgrade;
SET @mail_ddl=IF(EXISTS(SELECT 1 FROM information_schema.statistics WHERE table_schema=DATABASE() AND table_name='mailmessage' AND index_name='uk_mail_operation'),'SELECT 1','ALTER TABLE mailmessage ADD UNIQUE INDEX uk_mail_operation(serverId,operationId)');
PREPARE mail_upgrade FROM @mail_ddl; EXECUTE mail_upgrade; DEALLOCATE PREPARE mail_upgrade;
SET @mail_ddl=IF(EXISTS(SELECT 1 FROM information_schema.statistics WHERE table_schema=DATABASE() AND table_name='mailmessage' AND index_name='ix_mail_delivery'),'SELECT 1','ALTER TABLE mailmessage ADD INDEX ix_mail_delivery(sourceType,serverId,revokedAt,expireTime,sendTime)');
PREPARE mail_upgrade FROM @mail_ddl; EXECUTE mail_upgrade; DEALLOCATE PREPARE mail_upgrade;
CREATE TABLE IF NOT EXISTS `mailrecord` (
  playerId bigint NOT NULL COMMENT '角色ID',
  mailId bigint NOT NULL COMMENT '邮件ID',
  readTime bigint NOT NULL DEFAULT 0 COMMENT '首次阅读秒',
  claimTime bigint NOT NULL DEFAULT 0 COMMENT '完成领取秒',
  deleteTime bigint NOT NULL DEFAULT 0 COMMENT '删除秒',
  deleteReason tinyint NOT NULL DEFAULT 0 COMMENT '删除原因',
  claim_snapshot_json longtext NULL COMMENT '附件领取明细',
  PRIMARY KEY(playerId,mailId),
  KEY ix_record_mail(mailId,playerId),
  KEY ix_record_claim(claimTime),
  CONSTRAINT fk_record_mail FOREIGN KEY(mailId) REFERENCES mailmessage(id) ON DELETE CASCADE
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COMMENT='玩家邮件状态';
INSERT INTO mailrecord(playerId,mailId,readTime,claimTime,deleteTime,deleteReason,claim_snapshot_json)
SELECT toPlayerId,id,readTime,claimTime,deleteTime,deleteReason,claim_snapshot_json
FROM mailmessage WHERE toPlayerId>0 AND (readTime>0 OR claimTime>0 OR deleteTime>0 OR claim_snapshot_json IS NOT NULL)
ON DUPLICATE KEY UPDATE mailId=mailrecord.mailId;

-- ServerZone only. No per-player reads, delivery state or retry queues.
CREATE DATABASE IF NOT EXISTS zombie_global CHARACTER SET utf8mb4 COLLATE utf8mb4_bin;
USE zombie_global;
CREATE TABLE IF NOT EXISTS `notice` (
  Id BIGINT NOT NULL AUTO_INCREMENT COMMENT '公告编号',
  Revision BIGINT NOT NULL DEFAULT 1 COMMENT '每次保存递增',
  PublishNo BIGINT NOT NULL DEFAULT 0 COMMENT '首次及重新发布递增',
  CreateOperationId CHAR(32) NOT NULL COMMENT '创建草稿操作号',
  CreateRequestHash CHAR(64) NOT NULL COMMENT '创建请求摘要',
  LastOperationId CHAR(32) NOT NULL COMMENT '最后成功的写操作',
  LastRequestHash CHAR(64) NOT NULL COMMENT '最后一次请求摘要',
  Type TINYINT NOT NULL COMMENT '1版本 2维护 3修复 4其他',
  TabTitle VARCHAR(32) NOT NULL COMMENT '左侧页签标题',
  IconKey VARCHAR(128) NOT NULL DEFAULT '' COMMENT '客户端资源名',
  Title VARCHAR(128) NOT NULL COMMENT '公告标题',
  BodyJson JSON NOT NULL COMMENT '有序文本和图片块',
  SortOrder INT NOT NULL DEFAULT 0 COMMENT '数值越大越靠前',
  Scope TINYINT NOT NULL COMMENT '0全服 1指定区服',
  ServerIds JSON NOT NULL COMMENT '指定服整数数组，全服存空数组',
  ShowBeforeLogin TINYINT(1) NOT NULL DEFAULT 0 COMMENT '登录前公开',
  PopupBeforeLogin TINYINT(1) NOT NULL DEFAULT 0 COMMENT '登录页自动弹出',
  PopupOnEnter TINYINT(1) NOT NULL DEFAULT 0 COMMENT '进服自动弹出',
  PopupOnline TINYINT(1) NOT NULL DEFAULT 0 COMMENT '在线生效时自动弹出',
  Status TINYINT NOT NULL DEFAULT 0 COMMENT '0草稿 1发布 2下架',
  StartUtc DATETIME(3) NOT NULL COMMENT '展示开始，包含',
  EndUtc DATETIME(3) NULL COMMENT '展示结束，不包含',
  PublishedUtc DATETIME(3) NULL COMMENT '本批发布时间',
  ActivatedUtc DATETIME(3) NULL COMMENT '本批生效时间',
  CreatedUtc DATETIME(3) NOT NULL COMMENT '创建时间',
  UpdatedUtc DATETIME(3) NOT NULL COMMENT '最近编辑时间',
  PRIMARY KEY (Id),
  UNIQUE KEY ux_notice_create (CreateOperationId),
  KEY ix_notice_start (Status,StartUtc),
  KEY ix_notice_end (Status,EndUtc)
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_bin COMMENT='公告及区服投放范围';

-- GameAdmin owns the audit log. Include its DDL for a single-file notice upgrade.
CREATE DATABASE IF NOT EXISTS game_admin CHARACTER SET utf8mb4 COLLATE utf8mb4_bin;
USE game_admin;
CREATE TABLE IF NOT EXISTS notice_operation_log (
  Id BIGINT NOT NULL AUTO_INCREMENT PRIMARY KEY,
  OperationId VARCHAR(64) COLLATE utf8mb4_bin NOT NULL,
  AdminId BIGINT NOT NULL,
  AdminName VARCHAR(32) NOT NULL,
  `Action` VARCHAR(32) NOT NULL,
  NoticeId BIGINT NULL,
  Revision BIGINT NULL,
  TargetSummary TEXT NOT NULL,
  Outcome VARCHAR(16) NOT NULL DEFAULT 'Unknown' COMMENT 'Unknown 待核对，Success 成功，Rejected 已拒绝',
  ErrorMessage VARCHAR(500) NULL,
  CreatedUtc DATETIME(3) NOT NULL,
  FinishedUtc DATETIME(3) NULL,
  UNIQUE KEY ux_notice_operation (OperationId),
  KEY ix_notice_log_notice_id (NoticeId, Id)
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COMMENT='后台公告操作记录';

USE zombie_game;
