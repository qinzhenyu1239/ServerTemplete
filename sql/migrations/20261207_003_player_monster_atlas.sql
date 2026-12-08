CREATE TABLE IF NOT EXISTS `player_monster_atlas` (
  `player_id` bigint NOT NULL COMMENT '玩家ID',
  `atlas_id` int NOT NULL COMMENT 'MonsterAtlas.ID',
  `unlocked_at` datetime(6) NOT NULL DEFAULT CURRENT_TIMESTAMP(6) COMMENT '首次解锁时间',
  PRIMARY KEY (`player_id`,`atlas_id`),
  CONSTRAINT `fk_player_monster_atlas_player`
    FOREIGN KEY (`player_id`) REFERENCES `player` (`id`) ON DELETE CASCADE
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COMMENT='玩家怪物图鉴解锁记录';
