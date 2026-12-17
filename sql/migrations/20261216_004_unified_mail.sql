-- Unified mailbox, MySQL 5.7+
SET @mail_ddl=IF(EXISTS(SELECT 1 FROM information_schema.columns WHERE table_schema=DATABASE() AND table_name='mailmessage' AND column_name='targetType'),'SELECT 1','ALTER TABLE mailmessage ADD COLUMN targetType tinyint NOT NULL DEFAULT 1 COMMENT ''1个人 2区服 3全服''');
PREPARE mail_upgrade FROM @mail_ddl; EXECUTE mail_upgrade; DEALLOCATE PREPARE mail_upgrade;
SET @mail_ddl=IF(EXISTS(SELECT 1 FROM information_schema.columns WHERE table_schema=DATABASE() AND table_name='mailmessage' AND column_name='serverId'),'SELECT 1','ALTER TABLE mailmessage ADD COLUMN serverId int NOT NULL DEFAULT 0 COMMENT ''投递区服''');
PREPARE mail_upgrade FROM @mail_ddl; EXECUTE mail_upgrade; DEALLOCATE PREPARE mail_upgrade;
SET @mail_ddl=IF(EXISTS(SELECT 1 FROM information_schema.columns WHERE table_schema=DATABASE() AND table_name='mailmessage' AND column_name='registerBefore'),'SELECT 1','ALTER TABLE mailmessage ADD COLUMN registerBefore bigint NOT NULL DEFAULT 0 COMMENT ''创建角色截止秒，0不限''');
PREPARE mail_upgrade FROM @mail_ddl; EXECUTE mail_upgrade; DEALLOCATE PREPARE mail_upgrade;
SET @mail_ddl=IF(EXISTS(SELECT 1 FROM information_schema.columns WHERE table_schema=DATABASE() AND table_name='mailmessage' AND column_name='revokedAt'),'SELECT 1','ALTER TABLE mailmessage ADD COLUMN revokedAt bigint NOT NULL DEFAULT 0 COMMENT ''撤回时间''');
PREPARE mail_upgrade FROM @mail_ddl; EXECUTE mail_upgrade; DEALLOCATE PREPARE mail_upgrade;
SET @mail_ddl=IF(EXISTS(SELECT 1 FROM information_schema.columns WHERE table_schema=DATABASE() AND table_name='mailmessage' AND column_name='operatorName'),'SELECT 1','ALTER TABLE mailmessage ADD COLUMN operatorName varchar(128) NOT NULL DEFAULT '''' COMMENT ''发布管理员''');
PREPARE mail_upgrade FROM @mail_ddl; EXECUTE mail_upgrade; DEALLOCATE PREPARE mail_upgrade;
SET @mail_ddl=IF(EXISTS(SELECT 1 FROM information_schema.columns WHERE table_schema=DATABASE() AND table_name='mailmessage' AND column_name='revokedBy'),'SELECT 1','ALTER TABLE mailmessage ADD COLUMN revokedBy varchar(128) NOT NULL DEFAULT '''' COMMENT ''撤回管理员''');
PREPARE mail_upgrade FROM @mail_ddl; EXECUTE mail_upgrade; DEALLOCATE PREPARE mail_upgrade;
SET @mail_ddl=IF(EXISTS(SELECT 1 FROM information_schema.columns WHERE table_schema=DATABASE() AND table_name='mailmessage' AND column_name='requestHash'),'SELECT 1','ALTER TABLE mailmessage ADD COLUMN requestHash char(64) DEFAULT NULL COMMENT ''发布参数摘要''');
PREPARE mail_upgrade FROM @mail_ddl; EXECUTE mail_upgrade; DEALLOCATE PREPARE mail_upgrade;
SET @mail_ddl=IF(EXISTS(SELECT 1 FROM information_schema.statistics WHERE table_schema=DATABASE() AND table_name='mailmessage' AND index_name='ix_mail_public'),'SELECT 1','ALTER TABLE mailmessage ADD INDEX ix_mail_public(targetType,serverId,revokedAt,expireTime,sendTime)');
PREPARE mail_upgrade FROM @mail_ddl; EXECUTE mail_upgrade; DEALLOCATE PREPARE mail_upgrade;
SET @mail_ddl=IF(EXISTS(SELECT 1 FROM information_schema.statistics WHERE table_schema=DATABASE() AND table_name='mailmessage' AND index_name='ix_mail_admin'),'SELECT 1','ALTER TABLE mailmessage ADD INDEX ix_mail_admin(sourceType,serverId,id)');
PREPARE mail_upgrade FROM @mail_ddl; EXECUTE mail_upgrade; DEALLOCATE PREPARE mail_upgrade;
SET @mail_ddl=IF(EXISTS(SELECT 1 FROM information_schema.columns WHERE table_schema=DATABASE() AND table_name='mailmessage' AND column_name='operationId'),'SELECT 1','ALTER TABLE mailmessage ADD COLUMN operationId char(32) DEFAULT NULL COMMENT ''管理操作编号''');
PREPARE mail_upgrade FROM @mail_ddl; EXECUTE mail_upgrade; DEALLOCATE PREPARE mail_upgrade;
SET @mail_ddl=IF(EXISTS(SELECT 1 FROM information_schema.statistics WHERE table_schema=DATABASE() AND table_name='mailmessage' AND index_name='uk_mail_operation'),'SELECT 1','ALTER TABLE mailmessage ADD UNIQUE INDEX uk_mail_operation(serverId,operationId)');
PREPARE mail_upgrade FROM @mail_ddl; EXECUTE mail_upgrade; DEALLOCATE PREPARE mail_upgrade;
SET @mail_ddl=IF(EXISTS(SELECT 1 FROM information_schema.statistics WHERE table_schema=DATABASE() AND table_name='mailmessage' AND index_name='ix_mail_delivery'),'SELECT 1','ALTER TABLE mailmessage ADD INDEX ix_mail_delivery(sourceType,serverId,revokedAt,expireTime,sendTime)');
PREPARE mail_upgrade FROM @mail_ddl; EXECUTE mail_upgrade; DEALLOCATE PREPARE mail_upgrade;
CREATE TABLE IF NOT EXISTS `mailrecord` (
  playerId bigint NOT NULL COMMENT '角色ID',
  mailId bigint NOT NULL COMMENT '邮件ID',
  readTime bigint NOT NULL DEFAULT 0 COMMENT '首次阅读秒',
  claimTime bigint NOT NULL DEFAULT 0 COMMENT '完成领取秒',
  deleteTime bigint NOT NULL DEFAULT 0 COMMENT '删除秒',
  deleteReason tinyint NOT NULL DEFAULT 0 COMMENT '删除原因',
  claim_snapshot_json longtext NULL COMMENT '附件领取明细',
  PRIMARY KEY(playerId,mailId),
  KEY ix_record_mail(mailId,playerId),
  KEY ix_record_claim(claimTime),
  CONSTRAINT fk_record_mail FOREIGN KEY(mailId) REFERENCES mailmessage(id) ON DELETE CASCADE
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COMMENT='玩家邮件状态';
INSERT INTO mailrecord(playerId,mailId,readTime,claimTime,deleteTime,deleteReason,claim_snapshot_json)
SELECT toPlayerId,id,readTime,claimTime,deleteTime,deleteReason,claim_snapshot_json
FROM mailmessage WHERE toPlayerId>0 AND (readTime>0 OR claimTime>0 OR deleteTime>0 OR claim_snapshot_json IS NOT NULL)
ON DUPLICATE KEY UPDATE mailId=mailrecord.mailId;
