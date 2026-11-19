-- Apply to the selected game database; never replaces or clears player_item.
CREATE TABLE IF NOT EXISTS `player_item_use_operation` (
  `player_id` bigint NOT NULL,
  `operation_id` char(32) CHARACTER SET ascii COLLATE ascii_bin NOT NULL,
  `item_id` int NOT NULL,
  `response_json` longtext NOT NULL,
  `created_at` datetime(6) NOT NULL,
  PRIMARY KEY (`player_id`,`operation_id`)
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COMMENT='道具使用幂等结果';
