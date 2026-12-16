using System;
using System.Linq;
using System.Text;

namespace Game.Datas.DBEntities
{
    ///<summary>
    ///玩家邮件
    ///</summary>
    public partial class Mailmessage
    {
           public Mailmessage(){


           }
           /// <summary>
           /// Desc:邮件唯一ID
           /// Default:
           /// Nullable:False
           /// </summary>           
           public long id {get;set;}

           /// <summary>
           /// Desc:发件玩家，系统为-1
           /// Default:-1
           /// Nullable:False
           /// </summary>           
           public long fromPlayerId {get;set;}

           /// <summary>
           /// Desc:收件玩家
           /// Default:
           /// Nullable:False
           /// </summary>           
           public long toPlayerId {get;set;}

           /// <summary>
           /// Desc:
           /// Default:
           /// Nullable:False
           /// </summary>           
           public string msgBody {get;set;}

           /// <summary>
           /// Desc:旧协议兼容列，新业务不使用
           /// Default:0
           /// Nullable:False
           /// </summary>           
           public int status {get;set;}

           /// <summary>
           /// Desc:
           /// Default:0
           /// Nullable:False
           /// </summary>           
           public long sendTime {get;set;}

           /// <summary>
           /// Desc:旧数据保留列
           /// Default:0
           /// Nullable:False
           /// </summary>           
           public long userData {get;set;}

           /// <summary>
           /// Desc:
           /// Default:0
           /// Nullable:False
           /// </summary>           
           public long readTime {get;set;}

           /// <summary>
           /// Desc:0普通，1资源
           /// Default:0
           /// Nullable:False
           /// </summary>           
           public byte mailType {get;set;}

           /// <summary>
           /// Desc:发送时标题快照
           /// Default:
           /// Nullable:False
           /// </summary>           
           public string title {get;set;}

           /// <summary>
           /// Desc:来源类型
           /// Default:0
           /// Nullable:False
           /// </summary>           
           public int sourceType {get;set;}

           /// <summary>
           /// Desc:
           /// Default:
           /// Nullable:True
           /// </summary>           
           public string sourceKey {get;set;}

           /// <summary>
           /// Desc:到期Unix秒，0仅兼容旧邮件
           /// Default:0
           /// Nullable:False
           /// </summary>           
           public long expireTime {get;set;}

           /// <summary>
           /// Desc:附件领取Unix秒
           /// Default:0
           /// Nullable:False
           /// </summary>           
           public long claimTime {get;set;}

           /// <summary>
           /// Desc:删除Unix秒
           /// Default:0
           /// Nullable:False
           /// </summary>           
           public long deleteTime {get;set;}

           /// <summary>
           /// Desc:1玩家删除，2到期，3超容量
           /// Default:0
           /// Nullable:False
           /// </summary>           
           public byte deleteReason {get;set;}

           /// <summary>
           /// Desc:逐次领取的实际奖励、宝石实例与溢出明细
           /// Default:
           /// Nullable:True
           /// </summary>           
           public string claim_snapshot_json {get;set;}

    }
}
