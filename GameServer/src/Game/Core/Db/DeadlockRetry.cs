using System;
using MySqlConnector;
using SqlSugar;

namespace Game.Core.Db;

internal static class DeadlockRetry
{
    // Only retry a complete operation after InnoDB selected this transaction
    // as the victim. Timeouts and lost connections have different semantics.
    internal static bool TryRollback(SqlSugarClient db, Exception error, int attempt)
    {
        if (attempt != 0 || db.Ado.Transaction == null) return false;
        for (Exception cause = error; cause != null; cause = cause.InnerException)
        {
            if (cause is not MySqlException { Number: 1213 }) continue;
            try { db.Ado.RollbackTran(); }
            catch { return false; }
            return true;
        }
        return false;
    }
}
