/*
 *The MIT License (MIT)
 * Copyright (c) 2025 NewMedia Centre - Delft University of Technology
 *
 * Permission is hereby granted, free of charge, to any person obtaining a copy of this software
 * and associated documentation files (the "Software"), to deal in the Software without restriction,
 * including without limitation the rights to use, copy, modify, merge, publish, distribute, sublicense,
 * and/or sell copies of the Software, and to permit persons to whom the Software is furnished to do so,
 * subject to the following conditions:
 *
 * The above copyright notice and this permission notice shall be included in all copies or substantial
 * portions of the Software.
 *
 * THE SOFTWARE IS PROVIDED "AS IS", WITHOUT WARRANTY OF ANY KIND, EXPRESS OR IMPLIED, INCLUDING BUT NOT LIMITED
 * TO THE WARRANTIES OF MERCHANTABILITY, FITNESS FOR A PARTICULAR PURPOSE AND NONINFRINGEMENT. IN NO EVENT SHALL
 * THE AUTHORS OR COPYRIGHT HOLDERS BE LIABLE FOR ANY CLAIM, DAMAGES OR OTHER LIABILITY, WHETHER IN AN ACTION OF CONTRACT,
 * TORT OR OTHERWISE, ARISING FROM, OUT OF OR IN CONNECTION WITH THE SOFTWARE OR THE USE OR OTHER DEALINGS IN THE SOFTWARE.
 */

#region

using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Xml;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering;

#endregion

/// <summary>
/// Builds a kinematic robot prefab from a URDF inside Assets: one GameObject per link,
/// a <see cref="UrdfJoint"/> per joint, the visual meshes, and a <see cref="RobotTwin"/> on the root.
/// No physics: the twin follows robot:state. Mesh paths package://pkg/... resolve to the URDF's folder.
/// </summary>
public static class UrdfRobotBuilder
{
    /// <summary>
    /// Rotation from the mesh as Unity imports it (Collada Z-up, right-handed, axis conversion baked)
    /// to the link frame expressed in Unity by RobotFrame: -90 degrees about Unity's y (robot z).
    /// Determined from the FR3 meshes: with it, each imported link's bounds match the DAE geometry
    /// (node matrices applied) converted by RobotFrame.
    /// </summary>
    public static readonly Quaternion MeshImportCorrection = Quaternion.Euler(0, -90, 0);

    private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

    [MenuItem("HANDZONe/Build Robot From URDF...")]
    private static void BuildFromMenu()
    {
        var path = EditorUtility.OpenFilePanel("URDF to build", Application.dataPath, "urdf");
        if (string.IsNullOrEmpty(path)) return;

        var dataPath = Path.GetFullPath(Application.dataPath).Replace('\\', '/');
        var full = Path.GetFullPath(path).Replace('\\', '/');
        if (!full.StartsWith(dataPath + "/"))
        {
            EditorUtility.DisplayDialog("Build Robot From URDF", "Pick a URDF inside the project's Assets folder, next to its meshes.", "OK");
            return;
        }

        var prefab = Build("Assets" + full.Substring(dataPath.Length));
        if (prefab != null)
        {
            EditorGUIUtility.PingObject(prefab);
            Selection.activeObject = prefab;
        }
    }

    /// <summary>Builds the robot and saves it as a prefab next to the URDF. Returns the prefab.</summary>
    public static GameObject Build(string urdfAssetPath)
    {
        var doc = new XmlDocument();
        doc.Load(urdfAssetPath);
        var robotNode = doc.SelectSingleNode("/robot");
        var robotName = robotNode?.Attributes?["name"]?.Value ?? Path.GetFileNameWithoutExtension(urdfAssetPath);
        var urdfDir = Path.GetDirectoryName(urdfAssetPath)!.Replace('\\', '/');

        var links = doc.SelectNodes("/robot/link")!.Cast<XmlElement>().ToDictionary(l => l.GetAttribute("name"));
        var joints = doc.SelectNodes("/robot/joint")!.Cast<XmlElement>().ToList();
        var childLinks = new HashSet<string>(joints.Select(j => ((XmlElement)j.SelectSingleNode("child")!).GetAttribute("link")));
        var rootLinkName = links.Keys.First(l => !childLinks.Contains(l));

        var root = new GameObject(robotName.ToUpperInvariant());
        try
        {
            var linkObjects = new Dictionary<string, Transform>();
            var rootLink = CreateLink(links[rootLinkName], root.transform, urdfDir);
            linkObjects[rootLinkName] = rootLink;

            // Joints may appear in any order in the file: attach each once its parent link exists.
            var pending = new List<XmlElement>(joints);
            while (pending.Count > 0)
            {
                var ready = pending.FirstOrDefault(j => linkObjects.ContainsKey(((XmlElement)j.SelectSingleNode("parent")!).GetAttribute("link")));
                if (ready == null) throw new System.Exception("URDF joints do not form a tree from " + rootLinkName);
                pending.Remove(ready);

                var parent = linkObjects[((XmlElement)ready.SelectSingleNode("parent")!).GetAttribute("link")];
                var childName = ((XmlElement)ready.SelectSingleNode("child")!).GetAttribute("link");
                var child = CreateLink(links[childName], parent, urdfDir);
                linkObjects[childName] = child;
                AddJoint(child.gameObject, ready);
            }

            var twin = root.AddComponent<RobotTwin>();
            twin.baseLink = rootLink;
            twin.tcp = linkObjects.Keys.Where(n => n.EndsWith("_tcp")).Select(n => linkObjects[n]).FirstOrDefault()
                       ?? linkObjects.Values.Last();
            twin.fingerJoints = root.GetComponentsInChildren<UrdfJoint>(true)
                .Where(j => j.type == UrdfJointType.Prismatic && j.jointName.Contains("finger")).ToList();

            LogBounds(root.transform, rootLink);

            var prefabPath = $"{urdfDir}/{root.name}.prefab";
            var prefab = PrefabUtility.SaveAsPrefabAsset(root, prefabPath);
            Debug.Log($"UrdfRobotBuilder: built {prefabPath} ({linkObjects.Count} links, {joints.Count} joints, TCP {twin.tcp.name}).");
            return prefab;
        }
        finally
        {
            Object.DestroyImmediate(root);
        }
    }

    private static Transform CreateLink(XmlElement link, Transform parent, string urdfDir)
    {
        var go = new GameObject(link.GetAttribute("name"));
        go.transform.SetParent(parent, false);

        var index = 0;
        foreach (XmlElement visual in link.SelectNodes("visual")!)
        {
            var mesh = visual.SelectSingleNode("geometry/mesh") as XmlElement;
            if (mesh == null) continue; // primitives are not used by the Franka visuals

            var assetPath = ResolveMesh(mesh.GetAttribute("filename"), urdfDir);

            // Newly added meshes are imported with Unity's defaults; set the robot mesh settings once.
            if (AssetImporter.GetAtPath(assetPath) is ModelImporter importer && !importer.bakeAxisConversion)
            {
                RobotMeshImportSettings.Apply(importer);
                importer.SaveAndReimport();
            }

            var model = AssetDatabase.LoadAssetAtPath<GameObject>(assetPath);
            if (model == null)
            {
                Debug.LogWarning($"UrdfRobotBuilder: mesh not found: {assetPath}");
                continue;
            }

            var visualGo = new GameObject(index++ == 0 ? "Visual" : $"Visual{index}");
            visualGo.transform.SetParent(go.transform, false);
            ReadOrigin(visual, out var position, out var rotation);
            visualGo.transform.localPosition = position;
            visualGo.transform.localRotation = rotation;
            if (mesh.HasAttribute("scale"))
            {
                var s = ParseVector(mesh.GetAttribute("scale"));
                visualGo.transform.localScale = new Vector3((float)s[1], (float)s[2], (float)s[0]);
            }

            // A model with a single node carries that node's transform (here: mm->m scale and rotation)
            // on its root, so the correction is composed with it, not written over it.
            var instance = (GameObject)PrefabUtility.InstantiatePrefab(model, visualGo.transform);
            var own = model.transform;
            instance.transform.localPosition = MeshImportCorrection * own.localPosition;
            instance.transform.localRotation = MeshImportCorrection * own.localRotation;
            instance.transform.localScale = own.localScale;
            UseRenderPipelineMaterials(instance, urdfDir);
        }

        return go.transform;
    }

    /// <summary>
    /// Replaces the materials the mesh importer made (built-in shaders, pink under URP) with
    /// materials for the active render pipeline, keeping their colour. Saved in a Materials folder
    /// next to the URDF and reused between builds.
    /// </summary>
    private static void UseRenderPipelineMaterials(GameObject instance, string urdfDir)
    {
        var litShader = Shader.Find("Universal Render Pipeline/Lit");
        if (litShader == null || GraphicsSettings.defaultRenderPipeline == null) return;

        var folder = $"{urdfDir}/Materials";
        if (!AssetDatabase.IsValidFolder(folder)) AssetDatabase.CreateFolder(urdfDir, "Materials");

        foreach (var renderer in instance.GetComponentsInChildren<Renderer>(true))
        {
            var materials = renderer.sharedMaterials;
            for (var i = 0; i < materials.Length; i++)
            {
                var source = materials[i];
                if (source == null || source.shader == litShader) continue;

                var path = $"{folder}/{SafeName(source.name)}.mat";
                var material = AssetDatabase.LoadAssetAtPath<Material>(path);
                if (material == null)
                {
                    material = new Material(litShader) { name = source.name };
                    var colour = source.HasProperty("_BaseColor") ? source.GetColor("_BaseColor")
                        : source.HasProperty("_Color") ? source.color
                        : Color.gray;
                    material.SetColor("_BaseColor", colour);
                    if (material.HasProperty("_Smoothness")) material.SetFloat("_Smoothness", 0.4f);
                    AssetDatabase.CreateAsset(material, path);
                }

                materials[i] = material;
            }

            renderer.sharedMaterials = materials;
        }
    }

    private static string SafeName(string name) =>
        string.Concat(name.Select(c => Path.GetInvalidFileNameChars().Contains(c) ? '_' : c));

    private static void AddJoint(GameObject child, XmlElement jointNode)
    {
        var joint = child.AddComponent<UrdfJoint>();
        joint.jointName = jointNode.GetAttribute("name");
        joint.type = jointNode.GetAttribute("type") switch
        {
            "revolute" => UrdfJointType.Revolute,
            "continuous" => UrdfJointType.Continuous,
            "prismatic" => UrdfJointType.Prismatic,
            _ => UrdfJointType.Fixed
        };

        ReadOrigin(jointNode, out joint.originPosition, out joint.originRotation);

        var axis = jointNode.SelectSingleNode("axis") as XmlElement;
        var a = axis != null ? ParseVector(axis.GetAttribute("xyz")) : new[] { 1.0, 0, 0 };
        joint.axis = RobotFrame.ToUnity(a[0], a[1], a[2]).normalized;

        if (jointNode.SelectSingleNode("limit") is XmlElement limit)
        {
            joint.lower = ParseFloat(limit.GetAttribute("lower"));
            joint.upper = ParseFloat(limit.GetAttribute("upper"));
        }

        joint.SetPosition(0);
    }

    private static void ReadOrigin(XmlElement element, out Vector3 position, out Quaternion rotation)
    {
        position = Vector3.zero;
        rotation = Quaternion.identity;
        if (element.SelectSingleNode("origin") is not XmlElement origin) return;

        if (origin.HasAttribute("xyz"))
        {
            var p = ParseVector(origin.GetAttribute("xyz"));
            position = RobotFrame.ToUnity(p[0], p[1], p[2]);
        }

        if (origin.HasAttribute("rpy"))
        {
            var r = ParseVector(origin.GetAttribute("rpy"));
            rotation = RobotFrame.RpyToUnity(r[0], r[1], r[2]);
        }
    }

    private static string ResolveMesh(string filename, string urdfDir)
    {
        if (filename.StartsWith("package://"))
        {
            // package://<package>/<path>: the package root is the URDF's folder
            var rest = filename.Substring("package://".Length);
            var slash = rest.IndexOf('/');
            return $"{urdfDir}/{rest.Substring(slash + 1)}";
        }

        if (filename.StartsWith("file://")) filename = filename.Substring("file://".Length);
        return Path.IsPathRooted(filename) ? filename : $"{urdfDir}/{filename}";
    }

    /// <summary>Logs each link's visual bounds in the robot base frame (m) at the zero pose, to check mesh orientation.</summary>
    private static void LogBounds(Transform root, Transform baseLink)
    {
        var lines = new List<string>();
        var all = new Bounds();
        var any = false;
        foreach (var link in root.GetComponentsInChildren<Transform>().Where(t => t.Find("Visual") != null))
        {
            var b = new Bounds();
            var first = true;
            foreach (var filter in link.Find("Visual").GetComponentsInChildren<MeshFilter>())
            {
                var mb = filter.sharedMesh.bounds;
                for (var i = 0; i < 8; i++)
                {
                    var corner = mb.center + Vector3.Scale(mb.extents, new Vector3((i & 1) != 0 ? 1 : -1, (i & 2) != 0 ? 1 : -1, (i & 4) != 0 ? 1 : -1));
                    var local = baseLink.InverseTransformPoint(filter.transform.TransformPoint(corner));
                    var r = RobotFrame.PositionToRobot(local);
                    var p = new Vector3((float)r[0], (float)r[1], (float)r[2]);
                    if (first) { b = new Bounds(p, Vector3.zero); first = false; } else b.Encapsulate(p);
                }
            }

            if (first) continue;
            if (!any) { all = b; any = true; } else all.Encapsulate(b);
            lines.Add($"  {link.name}: x [{b.min.x:F3}, {b.max.x:F3}] y [{b.min.y:F3}, {b.max.y:F3}] z [{b.min.z:F3}, {b.max.z:F3}]");
        }

        Debug.Log("UrdfRobotBuilder: visual bounds in the robot base frame at zero pose (m)\n" + string.Join("\n", lines) +
                  $"\n  all: x [{all.min.x:F3}, {all.max.x:F3}] y [{all.min.y:F3}, {all.max.y:F3}] z [{all.min.z:F3}, {all.max.z:F3}]");
    }

    private static double[] ParseVector(string s) =>
        s.Split((char[])null, System.StringSplitOptions.RemoveEmptyEntries).Select(v => double.Parse(v, Inv)).ToArray();

    private static float ParseFloat(string s) =>
        string.IsNullOrEmpty(s) ? 0 : float.Parse(s, Inv);
}

/// <summary>
/// Import settings for URDF meshes: metres, axis conversion baked, no cameras, lights or animation.
/// Applied by the builder to the meshes it uses (not an AssetPostprocessor, which would make Unity
/// reimport every model in the project).
/// </summary>
public static class RobotMeshImportSettings
{
    public static void Apply(ModelImporter importer)
    {
        importer.useFileScale = true;
        importer.globalScale = 1;
        importer.bakeAxisConversion = true;
        importer.importCameras = false;
        importer.importLights = false;
        importer.importAnimation = false;
        importer.animationType = ModelImporterAnimationType.None;
        importer.isReadable = false;
    }
}
