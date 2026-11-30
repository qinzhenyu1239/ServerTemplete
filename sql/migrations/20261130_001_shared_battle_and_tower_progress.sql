-- 将章节专用战斗表迁移为章节、爬塔共用的战斗表，并新增线性爬塔赛季进度。
-- 旧表中的数据全部视为章节战斗：battle_type=1、season_id=0。

RENAME TABLE
  `player_stage_battle` TO `player_battle`,
  `player_stage_battle_operation` TO `player_battle_operation`;

ALTER TABLE `player_battle`
  ADD COLUMN `battle_type` tinyint unsigned NOT NULL DEFAULT 1
    COMMENT '战斗类型：1章节，2爬塔' AFTER `player_id`,
  ADD COLUMN `season_id` int NOT NULL DEFAULT 0
    COMMENT '赛季ID；非赛季玩法固定为0' AFTER `battle_type`,
  MODIFY COLUMN `stage_id` int NOT NULL COMMENT '关卡配置ID',
  DROP INDEX `idx_stage_battle_player`,
  DROP INDEX `idx_stage_battle_expire`,
  ADD KEY `idx_battle_player` (`player_id`,`battle_type`,`started_at`),
  ADD KEY `idx_battle_expire` (`status`,`expires_at`),
  ADD KEY `idx_battle_season` (`battle_type`,`season_id`,`player_id`),
  COMMENT='玩家通用战斗记录';

ALTER TABLE `player_battle_operation`
  DROP INDEX `uk_stage_battle_operation`,
  DROP INDEX `idx_stage_battle_operation_battle`,
  DROP INDEX `idx_stage_battle_operation_expire`,
  ADD UNIQUE KEY `uk_battle_operation` (`player_id`,`operation_id`),
  ADD KEY `idx_battle_operation_battle` (`battle_id`),
  ADD KEY `idx_battle_operation_expire` (`expires_at`),
  COMMENT='通用战斗请求幂等操作';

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
