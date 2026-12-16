namespace RigDiff.Core;

/// <summary>A plain explanation of an update, an app or a Buff finding, for the "What is this?" panels.</summary>
/// <param name="Source">Where "what it is" comes from.</param>
/// <param name="StepsLead">A line before the steps when they're only for later ("If it climbs again:").</param>
public sealed record Explanation(string WhatItIs, string? Source, IReadOnlyList<string> Usually, IReadOnlyList<string> Affects,
    string ToDo, IReadOnlyList<string> Steps, string? StepsLead);
