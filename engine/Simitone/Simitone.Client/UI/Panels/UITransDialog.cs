using FSO.Client.UI.Framework;
using System;

namespace Simitone.Client.UI.Panels
{
    /// <summary>
    /// DF-UI-07: kept as a compatibility wrapper that delegates directly to <see cref="UITravelTransition.RunDiagonal"/>
    /// so CAS and any legacy callers use the Dayframe diagonal blueprint transition instead of Simitone's teal stripe.
    /// </summary>
    public class UITransDialog : UIContainer
    {
        public UITransDialog(string transType, Action transAction)
        {
            var icon = string.Equals(transType, "cas", StringComparison.OrdinalIgnoreCase)
                ? "df_trans_cas.png"
                : "df_trans_lot_enter.png";
            UITravelTransition.RunDiagonal(icon, transAction, 0.3f);
        }
    }
}
