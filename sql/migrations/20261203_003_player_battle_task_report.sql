CREATE TABLE IF NOT EXISTS `player_task_progress_subject` (
  `player_id` bigint NOT NULL,
  `task_category` tinyint unsigned NOT NULL,
  `period_id` bigint unsigned NOT NULL,
  `task_id` int NOT NULL,
  `subject_id` int NOT NULL,
  PRIMARY KEY (`player_id`,`task_category`,`period_id`,`task_id`,`subject_id`)
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COMMENT='需要按技能或陷阱ID去重的任务事件';
