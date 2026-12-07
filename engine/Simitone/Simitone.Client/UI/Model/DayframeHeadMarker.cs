using FSO.Files.RC;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;

namespace Simitone.Client.UI.Model
{
    /// <summary>
    /// Dayframe (DF-UI-08): procedural 3D faceted flat-gold downward chevron (▼) floating above the selected Sim,
    /// replacing Simitone's 3D musical note (arrow.fsom) with an original non-musical, non-plumbob indicator.
    /// Satisfies Avatar.DrawHeadObject's Geoms.Count >= 2 contract synchronously without touching FreeSO.
    /// </summary>
    public static class DayframeHeadMarker
    {
        private static DGRP3DMesh CachedChevron;
        private static DGRP3DMesh CachedStar;
        private static Texture2D GoldTex;
        private static Texture2D DeepGoldTex;
        private static GraphicsDevice CachedDevice;

        public static DGRP3DMesh GetChevron(GraphicsDevice gd)
        {
            if (gd == null) return null;
            if (CachedChevron != null && CachedDevice == gd && GoldTex != null && !GoldTex.IsDisposed)
                return CachedChevron;

            CachedDevice = gd;
            GoldTex = MakeSolidTexture(gd, new Color(224, 174, 72, 255));
            DeepGoldTex = MakeSolidTexture(gd, new Color(172, 124, 42, 255));

            // Faceted downward chevron (▼) matching arrow.fsom's compact world-space scale (~0.36 half-width, ~0.40 half-height).
            var tip = new Vector3(0f, -0.40f, 0f);
            var leftWing = new Vector3(-0.36f, 0.34f, 0f);
            var rightWing = new Vector3(0.36f, 0.34f, 0f);
            var topNotch = new Vector3(0f, 0.04f, 0f);
            var frontPeak = new Vector3(0f, -0.06f, 0.13f);
            var backPeak = new Vector3(0f, -0.06f, -0.13f);

            var mainGeom = BuildFacetedChevron(gd, GoldTex, tip, leftWing, rightWing, topNotch, frontPeak, backPeak);

            // Second nested thin chevron band so Geoms.Count == 2 (pure flat second pass in Avatar.DrawHeadObject).
            var accentGeom = BuildFacetedChevron(
                gd,
                DeepGoldTex,
                new Vector3(0f, -0.34f, 0f),
                new Vector3(-0.30f, 0.28f, 0f),
                new Vector3(0.30f, 0.28f, 0f),
                new Vector3(0f, 0.02f, 0f),
                new Vector3(0f, -0.05f, 0.145f),
                new Vector3(0f, -0.05f, -0.145f));

            var mesh = (DGRP3DMesh)RuntimeHelpers.GetUninitializedObject(typeof(DGRP3DMesh));
            mesh.Version = DGRP3DMesh.CURRENT_VERSION;
            mesh.ReconstructVersion = DGRP3DMesh.CURRENT_RECONSTRUCT;
            mesh.Name = "df_chevron";
            mesh.MaskType = DGRP3DMaskType.None;
            mesh.Bounds = new BoundingBox(new Vector3(-0.36f, -0.40f, -0.15f), new Vector3(0.36f, 0.34f, 0.15f));
            mesh.Geoms = new List<Dictionary<Texture2D, DGRP3DGeometry>>
            {
                new Dictionary<Texture2D, DGRP3DGeometry> { { GoldTex, mainGeom } },
                new Dictionary<Texture2D, DGRP3DGeometry> { { DeepGoldTex, accentGeom } }
            };

            CachedChevron = mesh;
            return CachedChevron;
        }

        /// <summary>
        /// Procedural 3D faceted gold 5-pointed star above Superstar celebrity Sims, replacing Content/3D/star.fsom.
        /// </summary>
        public static DGRP3DMesh GetCelebrityStar(GraphicsDevice gd)
        {
            if (gd == null) return null;
            if (CachedStar != null && CachedDevice == gd && GoldTex != null && !GoldTex.IsDisposed)
                return CachedStar;

            if (CachedDevice != gd || GoldTex == null || GoldTex.IsDisposed)
            {
                CachedDevice = gd;
                GoldTex = MakeSolidTexture(gd, new Color(224, 174, 72, 255));
                DeepGoldTex = MakeSolidTexture(gd, new Color(172, 124, 42, 255));
            }

            var mainGeom = BuildFacetedStar(gd, GoldTex, outerRadius: 0.38f, innerRadius: 0.16f, thickness: 0.12f);
            var accentGeom = BuildFacetedStar(gd, DeepGoldTex, outerRadius: 0.30f, innerRadius: 0.13f, thickness: 0.135f);

            var mesh = (DGRP3DMesh)RuntimeHelpers.GetUninitializedObject(typeof(DGRP3DMesh));
            mesh.Version = DGRP3DMesh.CURRENT_VERSION;
            mesh.ReconstructVersion = DGRP3DMesh.CURRENT_RECONSTRUCT;
            mesh.Name = "df_star";
            mesh.MaskType = DGRP3DMaskType.None;
            mesh.Bounds = new BoundingBox(new Vector3(-0.40f, -0.40f, -0.15f), new Vector3(0.40f, 0.40f, 0.15f));
            mesh.Geoms = new List<Dictionary<Texture2D, DGRP3DGeometry>>
            {
                new Dictionary<Texture2D, DGRP3DGeometry> { { GoldTex, mainGeom } },
                new Dictionary<Texture2D, DGRP3DGeometry> { { DeepGoldTex, accentGeom } }
            };

            CachedStar = mesh;
            return CachedStar;
        }

        private static DGRP3DGeometry BuildFacetedStar(GraphicsDevice gd, Texture2D tex, float outerRadius, float innerRadius, float thickness)
        {
            var verts = new List<DGRP3DVert>(120);
            var indices = new List<int>(120);
            var ring = new Vector3[10];
            for (int i = 0; i < 10; i++)
            {
                double angle = Math.PI * 0.5 + i * (Math.PI / 5.0);
                float r = (i % 2 == 0) ? outerRadius : innerRadius;
                ring[i] = new Vector3((float)Math.Cos(angle) * r, (float)Math.Sin(angle) * r, 0f);
            }
            var frontPeak = new Vector3(0f, 0f, thickness);
            var backPeak = new Vector3(0f, 0f, -thickness);

            void AddFacet(Vector3 a, Vector3 b, Vector3 c)
            {
                var n = Vector3.Cross(b - a, c - a);
                if (n.LengthSquared() > 1e-8f) n.Normalize();
                else n = Vector3.UnitZ;
                int i0 = verts.Count;
                verts.Add(new DGRP3DVert(a, n, Vector2.Zero));
                verts.Add(new DGRP3DVert(b, n, new Vector2(1f, 0f)));
                verts.Add(new DGRP3DVert(c, n, new Vector2(0.5f, 1f)));
                indices.Add(i0); indices.Add(i0 + 1); indices.Add(i0 + 2);
                indices.Add(i0); indices.Add(i0 + 2); indices.Add(i0 + 1);
            }

            for (int i = 0; i < 10; i++)
            {
                var p0 = ring[i];
                var p1 = ring[(i + 1) % 10];
                AddFacet(frontPeak, p0, p1);
                AddFacet(backPeak, p1, p0);
            }

            var geom = new DGRP3DGeometry { Pixel = tex, SVerts = verts, SIndices = indices };
            geom.SComplete(gd);
            return geom;
        }

        private static Texture2D MakeSolidTexture(GraphicsDevice gd, Color color)
        {
            var tex = new Texture2D(gd, 2, 2);
            tex.SetData(new[] { color, color, color, color });
            return tex;
        }

        private static DGRP3DGeometry BuildFacetedChevron(
            GraphicsDevice gd,
            Texture2D tex,
            Vector3 tip,
            Vector3 leftWing,
            Vector3 rightWing,
            Vector3 topNotch,
            Vector3 frontPeak,
            Vector3 backPeak)
        {
            var verts = new List<DGRP3DVert>(48);
            var indices = new List<int>(48);

            void AddFacet(Vector3 a, Vector3 b, Vector3 c)
            {
                var n = Vector3.Cross(b - a, c - a);
                if (n.LengthSquared() > 1e-8f) n.Normalize();
                else n = Vector3.UnitZ;

                // Emit both windings with consistent outward normal so the marker stays solid regardless of cull handedness.
                int i0 = verts.Count;
                verts.Add(new DGRP3DVert(a, n, Vector2.Zero));
                verts.Add(new DGRP3DVert(b, n, new Vector2(1f, 0f)));
                verts.Add(new DGRP3DVert(c, n, new Vector2(0.5f, 1f)));
                indices.Add(i0);
                indices.Add(i0 + 1);
                indices.Add(i0 + 2);
                indices.Add(i0);
                indices.Add(i0 + 2);
                indices.Add(i0 + 1);
            }

            // Front 4 facets
            AddFacet(frontPeak, leftWing, tip);
            AddFacet(frontPeak, tip, rightWing);
            AddFacet(frontPeak, rightWing, topNotch);
            AddFacet(frontPeak, topNotch, leftWing);

            // Back 4 facets
            AddFacet(backPeak, tip, leftWing);
            AddFacet(backPeak, rightWing, tip);
            AddFacet(backPeak, topNotch, rightWing);
            AddFacet(backPeak, leftWing, topNotch);

            var geom = new DGRP3DGeometry
            {
                Pixel = tex,
                SVerts = verts,
                SIndices = indices
            };
            geom.SComplete(gd);
            return geom;
        }
    }
}
