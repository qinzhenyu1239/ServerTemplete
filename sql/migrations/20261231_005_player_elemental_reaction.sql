-- 每个角色只记录一次元素反应的首次解锁，主线和爬塔共用。
CREATE TABLE IF NOT EXISTS `player_elemental_reaction` (
  `player_id` bigint NOT NULL COMMENT '玩家ID',
  `reaction_id` int NOT NULL COMMENT 'ElementalReaction.ID',
  `unlocked_at` datetime(6) NOT NULL DEFAULT CURRENT_TIMESTAMP(6) COMMENT '首次解锁时间',
  PRIMARY KEY (`player_id`,`reaction_id`),
  CONSTRAINT `fk_player_elemental_reaction_player`
    FOREIGN KEY (`player_id`) REFERENCES `player` (`id`) ON DELETE CASCADE
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COMMENT='玩家元素反应图鉴解锁记录';
