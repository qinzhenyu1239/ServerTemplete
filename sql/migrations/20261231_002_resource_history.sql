-- 在目标游戏库执行。切换前停用旧版游戏服，避免旧逻辑覆盖多版回归记录。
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
