-- 每个玩家保存一套陷阱上阵布局。等级仍从 player_trap 读取。
CREATE TABLE IF NOT EXISTS `player_trap_layout` (
  `player_id` bigint(20) NOT NULL COMMENT '玩家ID',
  `placements_json` longtext NOT NULL COMMENT '陷阱及占用格子列表，空布局为 []',
  `version` bigint(20) unsigned NOT NULL DEFAULT '0' COMMENT '布局版本号',
  `updated_at` datetime(6) NOT NULL DEFAULT CURRENT_TIMESTAMP(6) ON UPDATE CURRENT_TIMESTAMP(6),
  PRIMARY KEY (`player_id`),
  CONSTRAINT `fk_player_trap_layout_player`
    FOREIGN KEY (`player_id`) REFERENCES `player` (`id`) ON DELETE CASCADE
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COMMENT='玩家陷阱上阵布局';

