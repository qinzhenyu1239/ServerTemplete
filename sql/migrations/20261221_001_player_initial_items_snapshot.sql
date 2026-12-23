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
