-- 选择目标游戏库后执行。
SET NAMES utf8mb4;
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
