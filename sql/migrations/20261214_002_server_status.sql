-- 在目标游戏库执行，保留已有区服的运营状态。
SET NAMES utf8mb4;

CREATE TABLE IF NOT EXISTS `server_status` (
  `server_id` int NOT NULL COMMENT '服务器ID，对应HttpServerZone.ID',
  `operation_status` tinyint NOT NULL DEFAULT 0 COMMENT '运营状态，0停服，1正常开放，2维护',
  `maintenance_notice` varchar(500) DEFAULT NULL COMMENT '维护公告',
  `maintenance_end_time` datetime DEFAULT NULL COMMENT '预计维护结束时间（UTC）',
  `update_time` datetime NOT NULL DEFAULT CURRENT_TIMESTAMP ON UPDATE CURRENT_TIMESTAMP COMMENT '最后更新时间',
  PRIMARY KEY (`server_id`)
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COMMENT='服务器运营状态';
