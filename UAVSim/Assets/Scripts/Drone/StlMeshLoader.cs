using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using UnityEngine;

/// <summary>
/// Shared STL-to-Mesh parsing, used by both CustomFrameLoader (loading a custom drone into the
/// flight scene) and CustomDroneBuilderUI (previewing a custom drone while placing mass nodes).
/// </summary>
public static class StlMeshLoader
{
    public const float MillimetersToMeters = 0.001f;

    // The source CAD tool is right-handed Z-up (+X right, +Y forward, +Z up); Unity is left-handed
    // Y-up (+X right, +Y up, +Z forward). The map that keeps the geometry is the axis swap
    // (x, y, z) -> (x, z, y). It is a reflection in coordinates (determinant -1), so mesh triangles
    // need their winding reversed (AddTriangle) and rotations cannot simply be pre-multiplied by a
    // quaternion (ConvertZUpToYUpRotation). Every CAD <-> Unity conversion goes through these.
    public static Vector3 ConvertZUpToYUp(Vector3 v)
    {
        return new Vector3(v.x, v.z, v.y);
    }

    /// <summary>
    /// Inverse of <see cref="ConvertZUpToYUp"/> (the same swap) - used by the drone builder UI to
    /// convert a point picked on the (already Y-up, meter-scale) preview mesh back into the STL's
    /// raw Z-up frame, matching what CustomFrameLoader expects for node positions.
    /// </summary>
    public static Vector3 ConvertYUpToZUp(Vector3 v)
    {
        return ConvertZUpToYUp(v);
    }

    /// <summary>
    /// A CAD-frame rotation as the same rotation in Unity axes (P R P, P the swap):
    /// result * ConvertZUpToYUp(v) == ConvertZUpToYUp(q * v). A reflected rotation turns the other
    /// way about the swapped axis, hence the negated vector part.
    /// </summary>
    public static Quaternion ConvertZUpToYUpRotation(Quaternion q)
    {
        return new Quaternion(-q.x, -q.z, -q.y, q.w);
    }

    /// <summary>
    /// The mass service's principal-axis rotation as a Rigidbody.inertiaTensorRotation that keeps
    /// the principal moments in the service's order. Swapping axes also swaps the second and third
    /// principal axes (P diag(Ix, Iy, Iz) P = diag(Ix, Iz, Iy)), so the converted rotation is
    /// followed by a quarter turn about X that puts them back.
    /// </summary>
    public static Quaternion ConvertZUpToYUpPrincipalAxes(Quaternion q)
    {
        return ConvertZUpToYUpRotation(q) * Quaternion.AngleAxis(90f, Vector3.right);
    }

    /// <summary>
    /// Parses an ASCII or binary STL into plain lists, already in Unity Y-up metres (the same values
    /// TryLoadStl puts in its Mesh). Thread-safe: creates no Unity object and does not log. Pass
    /// null for normals to skip them.
    /// </summary>
    public static bool TryParseStl(string path, List<Vector3> vertices, List<Vector3> normals, List<int> triangles, out string error)
    {
        try
        {
            byte[] bytes = File.ReadAllBytes(path);
            if (bytes.Length < 6)
                throw new InvalidDataException("The file is too small to be an STL.");

            if (LooksLikeBinaryStl(bytes))
                ReadBinaryStl(bytes, vertices, normals, triangles);
            else
                ReadAsciiStl(Encoding.UTF8.GetString(bytes), vertices, normals, triangles);

            if (vertices.Count == 0 || triangles.Count == 0)
                throw new InvalidDataException("The STL contains no triangles.");
            error = null;
            return true;
        }
        catch (Exception e)
        {
            error = e.Message;
            return false;
        }
    }

    public static bool TryLoadStl(string path, out Mesh mesh)
    {
        mesh = null;
        try
        {
            List<Vector3> vertices = new List<Vector3>();
            List<Vector3> normals = new List<Vector3>();
            List<int> triangles = new List<int>();
            if (!TryParseStl(path, vertices, normals, triangles, out string parseError))
                throw new InvalidDataException(parseError);

            mesh = new Mesh { name = Path.GetFileNameWithoutExtension(path) };
            if (vertices.Count > UInt16.MaxValue)
                mesh.indexFormat = UnityEngine.Rendering.IndexFormat.UInt32;
            mesh.SetVertices(vertices);
            mesh.SetTriangles(triangles, 0);
            mesh.SetNormals(normals);
            mesh.RecalculateBounds();
            return true;
        }
        catch (Exception e)
        {
            Debug.LogError($"[StlMeshLoader] Could not load STL '{path}': {e.Message}.");
            if (mesh != null) UnityEngine.Object.Destroy(mesh);
            mesh = null;
            return false;
        }
    }

    private static bool LooksLikeBinaryStl(byte[] bytes)
    {
        if (bytes.Length < 84) return false;
        uint triangleCount = BitConverter.ToUInt32(bytes, 80);
        return 84L + triangleCount * 50L == bytes.Length;
    }

    private static void ReadBinaryStl(byte[] data, List<Vector3> vertices, List<Vector3> normals, List<int> triangles)
    {
        int count = BitConverter.ToInt32(data, 80);
        for (int i = 0, offset = 84; i < count; i++, offset += 50)
        {
            Vector3 normal = new Vector3(ReadFloat(data, offset), ReadFloat(data, offset + 4), ReadFloat(data, offset + 8));
            AddTriangle(vertices, normals, triangles, normal,
                ReadVector(data, offset + 12), ReadVector(data, offset + 24), ReadVector(data, offset + 36));
        }
    }

    private static Vector3 ReadVector(byte[] data, int offset)
    {
        return new Vector3(ReadFloat(data, offset), ReadFloat(data, offset + 4), ReadFloat(data, offset + 8));
    }

    private static float ReadFloat(byte[] data, int offset)
    {
        return BitConverter.ToSingle(data, offset);
    }

    private static void ReadAsciiStl(string text, List<Vector3> vertices, List<Vector3> normals, List<int> triangles)
    {
        Vector3 currentNormal = Vector3.zero;
        List<Vector3> facet = new List<Vector3>(3);
        string[] lines = text.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries);
        foreach (string rawLine in lines)
        {
            string[] parts = rawLine.Trim().Split((char[])null, StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length == 5 && string.Equals(parts[0], "facet", StringComparison.OrdinalIgnoreCase) && string.Equals(parts[1], "normal", StringComparison.OrdinalIgnoreCase))
                currentNormal = ParseVector(parts, 2);
            else if (parts.Length == 4 && string.Equals(parts[0], "vertex", StringComparison.OrdinalIgnoreCase))
            {
                facet.Add(ParseVector(parts, 1));
                if (facet.Count == 3)
                {
                    AddTriangle(vertices, normals, triangles, currentNormal, facet[0], facet[1], facet[2]);
                    facet.Clear();
                }
            }
        }
    }

    private static Vector3 ParseVector(string[] values, int start)
    {
        return new Vector3(
            float.Parse(values[start], CultureInfo.InvariantCulture),
            float.Parse(values[start + 1], CultureInfo.InvariantCulture),
            float.Parse(values[start + 2], CultureInfo.InvariantCulture));
    }

    private static void AddTriangle(List<Vector3> vertices, List<Vector3> normals, List<int> triangles, Vector3 normal, Vector3 a, Vector3 b, Vector3 c)
    {
        // The axis swap is a reflection, so the 2nd and 3rd vertex trade places to keep the faces
        // wound outward (volume stays positive, faces stay visible).
        a = ConvertZUpToYUp(a);
        Vector3 second = ConvertZUpToYUp(c);
        c = ConvertZUpToYUp(b);
        b = second;
        if (normals != null)
        {
            normal = ConvertZUpToYUp(normal);
            if (normal.sqrMagnitude == 0f)
                normal = Vector3.Cross(b - a, c - a).normalized;
        }

        // STL files (e.g. OnShape/SolidWorks exports) are in millimeters; Unity uses meters.
        a *= MillimetersToMeters;
        b *= MillimetersToMeters;
        c *= MillimetersToMeters;

        int index = vertices.Count;
        vertices.Add(a); vertices.Add(b); vertices.Add(c);
        if (normals != null) { normals.Add(normal); normals.Add(normal); normals.Add(normal); }
        triangles.Add(index); triangles.Add(index + 1); triangles.Add(index + 2);
    }
}
