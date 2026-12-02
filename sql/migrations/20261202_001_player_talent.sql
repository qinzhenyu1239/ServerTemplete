-- Target zombie_game only; additive MySQL 5.7 migration for player talents.
USE `zombie_game`;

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

SET @talent_ddl=IF(
  EXISTS(SELECT 1 FROM information_schema.COLUMNS
    WHERE TABLE_SCHEMA=DATABASE() AND TABLE_NAME='player_talent_node' AND COLUMN_NAME='revision'),
  'SELECT 1',
  'ALTER TABLE `player_talent_node` ADD COLUMN `revision` bigint(20) unsigned NOT NULL DEFAULT ''0'' COMMENT ''同一玩家同一赛季整套天赋版本'' AFTER `level`');
PREPARE talent_stmt FROM @talent_ddl;
EXECUTE talent_stmt;
DEALLOCATE PREPARE talent_stmt;

CREATE TABLE IF NOT EXISTS `player_talent_operation` (
  `player_id` bigint(20) NOT NULL COMMENT '玩家ID',
  `operation_id` char(32) CHARACTER SET ascii COLLATE ascii_bin NOT NULL COMMENT '客户端幂等操作ID',
  `season_id` int(11) NOT NULL COMMENT '本次保存的TalentTree.Season',
  `request_hash` char(64) CHARACTER SET ascii COLLATE ascii_bin NOT NULL COMMENT '规范化请求内容的SHA-256',
  `result_status` int(11) NOT NULL DEFAULT '-1' COMMENT '-1处理中，其他为领域结果',
  `response_json` longtext NOT NULL COMMENT '首次执行的响应快照',
  `created_at` datetime(6) NOT NULL,
  `completed_at` datetime(6) NULL,
  `expires_at` datetime(6) NOT NULL,
  PRIMARY KEY (`player_id`,`operation_id`),
  KEY `idx_player_talent_operation_expiry` (`expires_at`),
  CONSTRAINT `fk_player_talent_operation_player`
    FOREIGN KEY (`player_id`) REFERENCES `player` (`id`) ON DELETE CASCADE
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COMMENT='天赋保存经济操作幂等记录';
