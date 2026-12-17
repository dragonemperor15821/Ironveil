using System;
using System.Collections.Generic;
using UnityEngine;

/// <summary>SCRATCH PROTOTYPE (Phase 3B): which light mesh stands in for which original mesh. The originals are only referenced.</summary>
public sealed class StandInCatalogue : ScriptableObject
{
    public const string ResourcePath = "Phase3BStandIns";

    [Serializable]
    public sealed class Entry
    {
        public Mesh source;
        public Mesh lod3;
        public Mesh lod2;
        public int sourceTriangles, lod3Triangles, lod2Triangles;
    }

    /// <summary>One material for both levels: the colours are in the vertices.</summary>
    public Material standInMaterial;
    public List<Entry> entries = new List<Entry>();
}
