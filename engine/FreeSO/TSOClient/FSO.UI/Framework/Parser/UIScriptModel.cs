/*
 * This Source Code Form is subject to the terms of the Mozilla Public License, v. 2.0.
 * If a copy of the MPL was not distributed with this file, You can obtain one at
 * http://mozilla.org/MPL/2.0/.
 */

using System.Collections.Generic;
using Microsoft.Xna.Framework;

namespace FSO.Client.UI.Framework.Parser
{
    public class UIGroup : UINode
    {
        public UINode SharedProperties { get; set; }
        public List<UINode> Children { get; set; } = new List<UINode>();
    }

    public class UINode
    {
        public string Name { get; set; }
        public string ID { get; set; }
        public Dictionary<string, string> Attributes { get; internal set; } = new Dictionary<string, string>();

        public Vector2 GetVector2(string name)
        {
            var att = Attributes[name];
            if (att != null)
            {
                att = att.Substring(1, att.Length - 2);
                var parts = att.Split(',');
                return new Vector2(float.Parse(parts[0]), float.Parse(parts[1]));
            }
            return Vector2.Zero;
        }

        public Color GetColor(string name)
        {
            var att = Attributes[name];
            return att != null ? UIScript.ParseRGB(att) : default(Color);
        }

        public Point GetPoint(string name)
        {
            var att = Attributes[name];
            if (att != null)
            {
                att = att.Substring(1, att.Length - 2);
                var parts = att.Split(',');
                return new Point(int.Parse(parts[0]), int.Parse(parts[1]));
            }
            return Point.Zero;
        }

        public void AddAtts(Dictionary<string, string> attributes)
        {
            foreach (var att in attributes)
            {
                Attributes[att.Key] = att.Value;
            }
        }

        public string this[string key]
        {
            get => Attributes.TryGetValue(key, out var val) ? val : null;
            set => Attributes[key] = value;
        }
    }
}
