using System;
using System.Linq;
using System.Text;

namespace Game.Datas.DBEntities
{
    ///<summary>
    ///服务器运营状态
    ///</summary>
    public partial class Server_status
    {
           public Server_status(){


           }
           /// <summary>
           /// Desc:服务器ID，对应HttpServerZone.ID
           /// Default:
           /// Nullable:False
           /// </summary>           
           public int server_id {get;set;}

           /// <summary>
           /// Desc:运营状态，0停服，1正常开放，2维护
           /// Default:0
           /// Nullable:False
           /// </summary>           
           public byte operation_status {get;set;}

           /// <summary>
           /// Desc:维护公告
           /// Default:
           /// Nullable:True
           /// </summary>           
           public string maintenance_notice {get;set;}

           /// <summary>
           /// Desc:预计维护结束时间（UTC）
           /// Default:
           /// Nullable:True
           /// </summary>           
           public DateTime? maintenance_end_time {get;set;}

           /// <summary>
           /// Desc:最后更新时间
           /// Default:CURRENT_TIMESTAMP
           /// Nullable:False
           /// </summary>           
           public DateTime update_time {get;set;}

    }
}
