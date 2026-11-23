using System;
using System.Linq;
using System.Text;

namespace Game.Datas.DBEntities
{
    ///<summary>
    ///邮件附件快照
    ///</summary>
    public partial class Mailattachment
    {
           public Mailattachment(){


           }
           /// <summary>
           /// Desc:邮件ID
           /// Default:
           /// Nullable:False
           /// </summary>           
           public long mailId {get;set;}

           /// <summary>
           /// Desc:附件展示顺序，从1开始
           /// Default:
           /// Nullable:False
           /// </summary>           
           public int sortOrder {get;set;}

           /// <summary>
           /// Desc:物品配置ID
           /// Default:
           /// Nullable:False
           /// </summary>           
           public int itemId {get;set;}

           /// <summary>
           /// Desc:奖励数量
           /// Default:
           /// Nullable:False
           /// </summary>           
           public long quantity {get;set;}

    }
}
