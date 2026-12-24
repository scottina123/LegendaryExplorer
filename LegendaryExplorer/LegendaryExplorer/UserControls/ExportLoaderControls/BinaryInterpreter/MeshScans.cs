using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using LegendaryExplorer.SharedUI.Interfaces;
using LegendaryExplorerCore.Gammtek.IO;
using LegendaryExplorerCore.Packages;
using LegendaryExplorerCore.Helpers;
using LegendaryExplorerCore.Unreal.Classes;
using static LegendaryExplorer.UserControls.ExportLoaderControls.BinaryNodeFactory;


namespace LegendaryExplorer.UserControls.ExportLoaderControls;

public partial class BinaryInterpreterWPF
{
    private static BinInterpNode MakeLazyFixedArrayNode(byte[] data, Endian endian, EndianReader bin, string name, int elementByteSize, Func<EndianReader, int, BinInterpNode> selector, int lazyThreshold = 64)
    {
        long headerPos = bin.Position;
        int count = bin.ReadInt32();
        if (count < 0 || count > 5097152)
        {
            throw new Exception($"Is this actually a list? {count} seems like an incorrect count");
        }
        long dataStart = bin.Position;
        if (count > lazyThreshold && elementByteSize > 0)
        {
            long totalBytes = (long)count * elementByteSize;
            SafeSkip(bin, totalBytes);
            return new BinInterpNodeLazy(headerPos, $"{name} ({count})", _ =>
            {
                var lazyReader = new EndianReader(new MemoryStream(data, false)) { Endian = endian };
                lazyReader.JumpTo(dataStart);
                return ReadList(count, idx => selector(lazyReader, idx));
            })
            {
                Length = 4
            };
        }
        return new BinInterpNode(headerPos, $"{name} ({count})")
        {
            Length = 4,
            Items = ReadList(count, idx => selector(bin, idx))
        };
    }

    private IEnumerable<ITreeItem> StartStaticMeshScan(byte[] data, ref int binarystart)
    {
        return StartStaticMeshScan(data, ref binarystart, out _);
    }

    private IEnumerable<ITreeItem> StartStaticMeshScan(byte[] data, ref int binarystart, out bool succeeded)
    {
        succeeded = false;
        var subnodes = new List<ITreeItem>();
        try
        {
            var matOffsets = new List<long>();
            var endian = CurrentLoadedExport.FileRef.Endian;
            var bin = new EndianReader(new MemoryStream(data)) { Endian = endian };
            bin.JumpTo(binarystart);

            subnodes.Add(MakeBoxSphereBoundsNode(bin, "Bounds"));
            subnodes.Add(MakeEntryNode(bin, "BodySetup", Pcc));
            subnodes.Add(MakekDOPTreeNode(bin));

            subnodes.Add(MakeInt32Node(bin, "InternalVersion"));
            int count;
            bool bUseFullPrecisionUVs;
            int numTexCoords;
            int numVertices;
            if (Pcc.Game == MEGame.UDK)
            {
                // Unsure how accurate these are.
                subnodes.Add(MakeBoolIntNode(bin, "bHaveSourceData", out bool hasSourceData));
                if (hasSourceData)
                {
                    // Not sure how to serialize this
                }


                subnodes.Add(MakeInt32Node(bin, "OptimizationSettings"));
                subnodes.Add(MakeBoolIntNode(bin, "bHasBeenSimplified"));
                subnodes.Add(MakeBoolIntNode(bin, "bIsMeshProxy"));
            }

            subnodes.Add(MakeArrayNode(bin, "LODModels", i =>
            {
                BinInterpNode lodNode = new BinInterpNode(bin.Position, $"{i}")
                {
                    IsExpanded = true
                };
                try
                {
                    EBulkDataFlags rawTriFlags = (EBulkDataFlags)bin.ReadUInt32();
                    lodNode.Items.Add(new BinInterpNode(bin.Position - 4, $"BulkDataFlags: {rawTriFlags}") { Length = 4 });
                    lodNode.Items.Add(new BinInterpNode(bin.Position, $"Element Count: {count = bin.ReadInt32()}") { Length = 4 });
                    lodNode.Items.Add(MakeInt32Node(bin, "BulkDataSizeOnDisk", out int rawTriSizeOnDisk));
                    lodNode.Items.Add(MakeInt32Node(bin, "BulkDataOffsetInFile"));
                    bool rawTriInline = (rawTriFlags & (EBulkDataFlags.BULKDATA_StoreInSeparateFile | EBulkDataFlags.BULKDATA_Unused)) == 0;
                    if (!rawTriInline || rawTriSizeOnDisk == 0)
                    {
                        lodNode.Items.Add(new BinInterpNode(bin.Position, $"RawTriangles ({count}, external/unused)"));
                    }
                    else if ((rawTriFlags & EBulkDataFlags.BULKDATA_SerializeCompressed) != 0)
                    {
                        long rawTriPos = bin.Position;
                        SafeSkip(bin, rawTriSizeOnDisk);
                        lodNode.Items.Add(new BinInterpNode(rawTriPos, $"RawTriangles ({count}, compressed {rawTriSizeOnDisk} bytes)") { Length = rawTriSizeOnDisk });
                    }
                    else
                    {
                        lodNode.Items.Add(new BinInterpNode(bin.Position, $"RawTriangles ({count})")
                        {
                            Items = ReadList(count, j =>
                            {
                                return new BinInterpNode(bin.Position, $"{j}")
                                {
                                    Items =
                                        {
                                            new BinInterpNode(bin.Position, "Vertices")
                                            {
                                                Items = ReadList(3, k => MakeVectorNode(bin, $"{k}"))
                                            },
                                            new BinInterpNode(bin.Position, "UVs")
                                            {
                                                Items = ReadList(3, k => new BinInterpNode(bin.Position, $"UV[{k}]")
                                                {
                                                    Items = ReadList(8, l => MakeVector2DNode(bin, $"{l}"))
                                                })
                                            },
                                            new BinInterpNode(bin.Position, "Colors")
                                            {
                                                Items = ReadList(3, k => MakeColorNode(bin, $"{k}"))
                                            },
                                            MakeInt32Node(bin, "MaterialIndex"),
                                            ListInitHelper.ConditionalAdd(Pcc.Game >= MEGame.ME3, () => new ITreeItem[] {MakeInt32Node(bin, "FragmentIndex")}),
                                            MakeUInt32Node(bin, "SmoothingMask"),
                                            MakeInt32Node(bin, "NumUVs"),
                                            ListInitHelper.ConditionalAddOne<ITreeItem>(Pcc.Game == MEGame.UDK, () => MakeBoolIntNode(bin, "bExplicitNormals")),
                                            ListInitHelper.ConditionalAdd(Pcc.Game >= MEGame.ME3, () => new ITreeItem[]
                                            {
                                                new BinInterpNode(bin.Position, "TangentX")
                                                {
                                                    Items = ReadList(3, k => MakeVectorNode(bin, $"{k}"))
                                                },
                                                new BinInterpNode(bin.Position, "TangentY")
                                                {
                                                    Items = ReadList(3, k => MakeVectorNode(bin, $"{k}"))
                                                },
                                                new BinInterpNode(bin.Position, "TangentZ")
                                                {
                                                    Items = ReadList(3, k => MakeVectorNode(bin, $"{k}"))
                                                },
                                                MakeBoolIntNode(bin, "bOverrideTangentBasis")
                                            })
                                        }
                                };
                            })
                        });
                    }
                    lodNode.Items.Add(MakeArrayNode(bin, "Elements", j =>
                    {
                        matOffsets.Add(bin.Position);
                        BinInterpNode node = new BinInterpNode(bin.Position, $"{j}");
                        node.Items.Add(MakeMaterialEntryNode(bin, "Material"));
                        node.Items.Add(MakeBoolIntNode(bin, "EnableCollision"));
                        node.Items.Add(MakeBoolIntNode(bin, "OldEnableCollision"));
                        node.Items.Add(MakeBoolIntNode(bin, "bEnableShadowCasting"));
                        node.Items.Add(MakeUInt32Node(bin, "FirstIndex"));
                        node.Items.Add(MakeUInt32Node(bin, "NumTriangles"));
                        node.Items.Add(MakeUInt32Node(bin, "MinVertexIndex"));
                        node.Items.Add(MakeUInt32Node(bin, "MaxVertexIndex"));
                        node.Items.Add(MakeInt32Node(bin, "MaterialIndex"));
                        node.Items.Add(ListInitHelper.ConditionalAdd(Pcc.Game >= MEGame.ME3, () => new ITreeItem[]
                        {
                                MakeArrayNode(bin, "Fragments", k => new BinInterpNode(bin.Position, $"{k}")
                                {
                                    Items =
                                    {
                                        MakeInt32Node(bin, "BaseIndex"),
                                        MakeInt32Node(bin, "NumPrimitives")
                                    }
                                }),
                                MakeBoolByteNode(bin, "LoadPlatformData")
                            //More stuff here if LoadPlatformData is true, but I don't think it ever is in ME3
                        }));
                        return node;
                    }));
                    var posVertBufNode = new BinInterpNode(bin.Position, "PositionVertexBuffer");
                    posVertBufNode.Items.Add(MakeUInt32Node(bin, "Stride"));
                    posVertBufNode.Items.Add(MakeUInt32Node(bin, "NumVertices"));
                    if (Pcc.Game == MEGame.ME3 || Pcc.Game.IsLEGame())
                    {
                        posVertBufNode.Items.Add(MakeUInt32Node(bin, "unk"));
                    }
                    posVertBufNode.Items.Add(MakeInt32Node(bin, "FVector size", out int fVecSize));
                    posVertBufNode.Items.Add(MakeLazyFixedArrayNode(data, endian, bin, "VertexData", fVecSize == 12 ? 12 : 0, (r, k) => MakeVectorNode(r, $"{k}")));
                    lodNode.Items.Add(posVertBufNode);

                    var vertBufNode = new BinInterpNode(bin.Position, "VertexBuffer");
                    vertBufNode.Items.Add(new BinInterpNode(bin.Position, $"NumTexCoords: {numTexCoords = bin.ReadInt32()}"));
                    vertBufNode.Items.Add(MakeUInt32Node(bin, "Stride"));
                    vertBufNode.Items.Add(MakeUInt32Node(bin, "NumVertices"));
                    vertBufNode.Items.Add(new BinInterpNode(bin.Position, $"bUseFullPrecisionUVs: {bUseFullPrecisionUVs = bin.ReadBoolInt()}"));
                    if (Pcc.Game == MEGame.ME3 || Pcc.Game.IsLEGame())
                    {
                        vertBufNode.Items.Add(MakeUInt32Node(bin, "unk"));
                    }
                    vertBufNode.Items.Add(MakeInt32Node(bin, "element size", out int vertElemSize));
                    int expectedVertElemSize = 8 + (Pcc.Game < MEGame.ME3 ? 4 : 0) + numTexCoords * (bUseFullPrecisionUVs ? 8 : 4);
                    bool capturedFullPrec = bUseFullPrecisionUVs;
                    int capturedNumTexCoords = numTexCoords;
                    bool isPreMe3 = Pcc.Game < MEGame.ME3;
                    vertBufNode.Items.Add(MakeLazyFixedArrayNode(data, endian, bin, "VertexData", vertElemSize == expectedVertElemSize ? vertElemSize : 0, (r, k) =>
                    {
                        var vNode = new BinInterpNode(r.Position, $"{k}");
                        vNode.Items.Add(MakePackedNormalNode(r, "TangentX"));
                        vNode.Items.Add(MakePackedNormalNode(r, "TangentZ"));
                        if (isPreMe3)
                        {
                            vNode.Items.Add(MakeColorNode(r, "Color"));
                        }
                        for (int l = 0; l < capturedNumTexCoords; l++)
                        {
                            vNode.Items.Add(capturedFullPrec ? MakeVector2DNode(r, $"UV[{l}]") : MakeVector2DHalfNode(r, $"UV[{l}]"));
                        }
                        return vNode;
                    }));
                    lodNode.Items.Add(vertBufNode);

                    if (Pcc.Game >= MEGame.ME3)
                    {
                        var colorVertNode = new BinInterpNode(bin.Position, "ColorVertexBuffer");
                        colorVertNode.Items.Add(MakeUInt32Node(bin, "Stride"));
                        colorVertNode.Items.Add(new BinInterpNode(bin.Position, $"NumVertices: {numVertices = bin.ReadInt32()}"));
                        if (numVertices > 0)
                        {
                            colorVertNode.Items.Add(MakeInt32Node(bin, "FColor size", out int fColorSize));
                            colorVertNode.Items.Add(MakeLazyFixedArrayNode(data, endian, bin, "VertexData", fColorSize == 4 ? 4 : 0, (r, k) => MakeColorNode(r, $"{k}")));
                        }
                        lodNode.Items.Add(colorVertNode);
                    }
                    if (Pcc.Game.IsMEGame())
                    {
                        var shadowExtNode = new BinInterpNode(bin.Position, "ShadowExtrusionVertexBuffer");
                        shadowExtNode.Items.Add(MakeUInt32Node(bin, "Stride"));
                        shadowExtNode.Items.Add(MakeUInt32Node(bin, "NumVertices"));
                        shadowExtNode.Items.Add(MakeInt32Node(bin, "float size", out int shadowFloatSize));
                        shadowExtNode.Items.Add(MakeLazyFixedArrayNode(data, endian, bin, "VertexData", shadowFloatSize == 4 ? 4 : 0, (r, k) => MakeFloatNode(r, $"ShadowExtrusionPredicate {k}")));
                        lodNode.Items.Add(shadowExtNode);
                    }
                    lodNode.Items.Add(MakeUInt32Node(bin, "NumVertices"));
                    lodNode.Items.Add(MakeInt32Node(bin, "ushort size"));
                    lodNode.Items.Add(MakeLazyFixedArrayNode(data, endian, bin, "IndexBuffer", 2, (r, j) => MakeUInt16Node(r, $"{j}")));
                    lodNode.Items.Add(MakeInt32Node(bin, "ushort size"));
                    lodNode.Items.Add(MakeLazyFixedArrayNode(data, endian, bin, "WireframeIndexBuffer", 2, (r, j) => MakeUInt16Node(r, $"{j}")));
                    if (Pcc.Game.IsMEGame())
                    {
                        lodNode.Items.Add(MakeInt32Node(bin, "FMeshEdge size", out int edgeSize));
                        lodNode.Items.Add(MakeLazyFixedArrayNode(data, endian, bin, "Edges", edgeSize == 16 ? 16 : 0, (r, j) => new BinInterpNode(r.Position, $"{j}")
                        {
                            Items =
                            {
                                MakeInt32Node(r, "Vertices[0]"),
                                MakeInt32Node(r, "Vertices[1]"),
                                MakeInt32Node(r, "Faces[0]"),
                                MakeInt32Node(r, "Faces[1]"),
                            }
                        }));
                        lodNode.Items.Add(MakeLazyFixedArrayNode(data, endian, bin, "ShadowTriangleDoubleSided", 1, (r, j) => MakeByteNode(r, $"{j}")));
                    }
                    else
                    {
                        lodNode.Items.Add(MakeInt32Node(bin, "ushort size"));
                        lodNode.Items.Add(MakeLazyFixedArrayNode(data, endian, bin, "AdjacencyIndexBuffer", 2, (r, j) => MakeUInt16Node(r, $"{j}"))); // Version 841+
                    }
                    lodNode.Items.Add(ListInitHelper.ConditionalAdd(Pcc.Game == MEGame.ME1, () => new List<ITreeItem>
                        {
                            MakeUInt32Node(bin, "unk"),
                            MakeUInt32Node(bin, "BulkDataFlags"),
                            MakeInt32Node(bin, "ElementCount"),
                            new BinInterpNode(bin.Position, $"BulkDataSizeOnDisk: {count = bin.ReadInt32()}"),
                            MakeInt32Node(bin, "BulkDataOffsetInFile"),
                            ListInitHelper.ConditionalAdd(count > 0, () =>
                            {
                                ITreeItem node = new BinInterpNode(bin.Position, $"XML file ({count} bytes)") {Length = count};
                                bin.Skip(count);
                                return new []{node};
                            })
                        }));
                }
                catch (Exception ex)
                {
                    lodNode.Items.Add(new BinInterpNode { Header = $"Error reading binary data: {ex}" });
                }
                return lodNode;
            }));

            if (Pcc.Game == MEGame.ME1)
            {
                subnodes.Add(MakeUInt32Node(bin, "unk"));
                subnodes.Add(MakeUInt32Node(bin, "unk"));
                subnodes.Add(MakeUInt32Node(bin, "unk"));
                subnodes.Add(MakeUInt32Node(bin, "unk"));
                subnodes.Add(MakeUInt32Node(bin, "unk"));
            }
            else
            {
                subnodes.Add(MakeUInt32Node(bin, "LODInfo (Editor only) / unk1"));
                subnodes.Add(new BinInterpNode(bin.Position, $"ThumbnailAngle: (Pitch: {bin.ReadInt32()}, Yaw: {bin.ReadInt32()}, Roll: {bin.ReadInt32()})"));
                subnodes.Add(MakeFloatNode(bin, "ThumbnailDistance"));
                if (Pcc.Game.IsMEGame())
                {
                    subnodes.Add(MakeUInt32Node(bin, "unk"));
                }
                if (Pcc.Game >= MEGame.ME3)
                {
                    subnodes.Add(MakeStringNode(bin, "HighResSourceMeshName", Pcc.Game));
                    subnodes.Add(MakeUInt32Node(bin, "HighResSourceMeshCRC"));
                    subnodes.Add(MakeGuidNode(bin, "LightingGuid"));
                }
                if (Pcc.Game == MEGame.UDK)
                {
                    subnodes.Add(MakeUInt32Node(bin, "VertexPositionVersionNumber"));
                    subnodes.Add(MakeArrayNode(bin, "CachedStreamingTextureFactors", j => MakeFloatNode(bin, $"{j}")));
                    subnodes.Add(MakeBoolIntNode(bin, "bRemoveDegenerates"));
                    subnodes.Add(MakeBoolIntNode(bin, "bPerLODStaticLightingForInstancing"));
                    subnodes.Add(MakeBoolIntNode(bin, "ConsolePreallocateInstanceCount"));
                }
            }

            binarystart = (int)bin.Position;
            succeeded = true;
            return subnodes.Prepend(new BinInterpNode("Materials")
            {
                IsExpanded = true,
                Items = ReadList(matOffsets.Count, i =>
                {
                    bin.JumpTo(matOffsets[i]);
                    var matNode = MakeMaterialEntryNode(bin, $"Material[{i}]");
                    try
                    {
                        if (Pcc.GetEntry(bin.Skip(-4).ReadInt32()) is ExportEntry matExport)
                        {
                            matNode.Items.AddRange(MakeMaterialTextureNodes(matExport));
                        }
                    }
                    catch
                    {
                        matNode.Items.Add(new BinInterpNode("Error reading Material!"));
                    }

                    return matNode;
                })
            });
        }
        catch (Exception ex)
        {
            subnodes.Add(new BinInterpNode { Header = $"Error reading binary data: {ex}" });
        }

        return subnodes;
    }
    private IEnumerable<ITreeItem> StartFracturedStaticMeshScan(byte[] data, ref int binarystart)
    {
        var subnodes = new List<ITreeItem>();
        try
        {
            subnodes.AddRange(StartStaticMeshScan(data, ref binarystart, out bool baseSucceeded));
            if (!baseSucceeded)
            {
                return subnodes;
            }
            var bin = new EndianReader(new MemoryStream(data)) { Endian = CurrentLoadedExport.FileRef.Endian };
            bin.JumpTo(binarystart);

            subnodes.Add(MakeEntryNode(bin, "SourceStaticMesh", Pcc));
            subnodes.Add(MakeArrayNode(bin, "Fragments", i => new BinInterpNode(bin.Position, $"{i}")
            {
                Items =
                    {
                        MakeVectorNode(bin, "Center"),
                        new BinInterpNode(bin.Position, "ConvexElem")
                        {
                            Items =
                            {
                                MakeArrayNode(bin, "VertexData", j => MakeVectorNode(bin, $"{j}")),
                                MakeArrayNode(bin, "PermutedVertexData", j => MakeQuatNode(bin, $"{j}")), //actually planes, not quats
                                MakeArrayNode(bin, "FaceTriData", j => MakeInt32Node(bin, $"{j}")),
                                MakeArrayNode(bin, "EdgeDirections", j => MakeVectorNode(bin, $"{j}")),
                                MakeArrayNode(bin, "FaceNormalDirections", j => MakeVectorNode(bin, $"{j}")),
                                MakeArrayNode(bin, "FacePlaneData", j => MakeQuatNode(bin, $"{j}")), //actually planes, not quats
                                MakeBoxNode(bin, "ElemBox")
                            }
                        },
                        MakeBoxSphereBoundsNode(bin, "Bounds"),
                        ListInitHelper.ConditionalAdd(Pcc.Game >= MEGame.ME3, () => new ITreeItem[]
                        {
                            MakeArrayNode(bin, "Neighbours", j => MakeByteNode(bin, $"{j}")),
                            MakeBoolIntNode(bin, "bCanBeDestroyed"),
                            MakeBoolIntNode(bin, "bRootFragment"),
                            MakeBoolIntNode(bin, "bNeverSpawnPhysicsChunk"),
                            MakeVectorNode(bin, "AverageExteriorNormal"),
                            MakeArrayNode(bin, "NeighbourDims", j => MakeFloatNode(bin, $"{j}")),
                        })
                    }
            }));
            subnodes.Add(MakeInt32Node(bin, "CoreFragmentIndex"));
            if (Pcc.Game >= MEGame.ME3)
            {
                subnodes.Add(MakeInt32Node(bin, "InteriorElementIndex"));
                subnodes.Add(MakeVectorNode(bin, "CoreMeshScale3D"));
                subnodes.Add(MakeVectorNode(bin, "CoreMeshOffset"));
                subnodes.Add(MakeRotatorNode(bin, "CoreMeshRotation"));
                subnodes.Add(MakeVectorNode(bin, "PlaneBias"));
                subnodes.Add(MakeUInt16Node(bin, "NonCriticalBuildVersion"));
                subnodes.Add(MakeUInt16Node(bin, "LicenseeNonCriticalBuildVersion"));
            }
        }
        catch (Exception ex)
        {
            subnodes.Add(new BinInterpNode { Header = $"Error reading binary data: {ex}" });
        }

        return subnodes;
    }

    private BinInterpNode MakekDOPTreeNode(EndianReader bin)
    {
        bool bIsLeaf;
        return new BinInterpNode(bin.Position, "kDOPTree")
        {
            IsExpanded = true,
            Items =
                {
                    ListInitHelper.ConditionalAdd(Pcc.Game >= MEGame.ME3, () => new ITreeItem[]
                    {
                        new BinInterpNode(bin.Position, "RootBound")
                        {
                            Items =
                            {
                                MakeFloatNode(bin, "Min[0]"),
                                MakeFloatNode(bin, "Min[1]"),
                                MakeFloatNode(bin, "Min[2]"),
                                MakeFloatNode(bin, "Max[0]"),
                                MakeFloatNode(bin, "Max[1]"),
                                MakeFloatNode(bin, "Max[2]")
                            }
                        }
                    }),
                    MakeInt32Node(bin, "kDOPNodeSize"),
                    MakeArrayNode(bin, "Nodes", i => new BinInterpNode(bin.Position, $"{i}")
                    {
                        Items =
                        {
                            ListInitHelper.ConditionalAdd(Pcc.Game >= MEGame.ME3, () => new ITreeItem[]
                            {
                                new BinInterpNode(bin.Position, "BoundingVolume")
                                {
                                    IsExpanded = true,
                                    Items =
                                    {
                                        MakeByteNode(bin, "Min[0]"),
                                        MakeByteNode(bin, "Min[1]"),
                                        MakeByteNode(bin, "Min[2]"),
                                        MakeByteNode(bin, "Max[0]"),
                                        MakeByteNode(bin, "Max[1]"),
                                        MakeByteNode(bin, "Max[2]")
                                    }
                                }
                            },() => new List<ITreeItem>
                            {
                                new BinInterpNode(bin.Position, "BoundingVolume")
                                {
                                    Items =
                                    {
                                        MakeFloatNode(bin, "Min[0]"),
                                        MakeFloatNode(bin, "Min[1]"),
                                        MakeFloatNode(bin, "Min[2]"),
                                        MakeFloatNode(bin, "Max[0]"),
                                        MakeFloatNode(bin, "Max[1]"),
                                        MakeFloatNode(bin, "Max[2]")
                                    }
                                },
                                new BinInterpNode(bin.Position, $"bIsLeaf: {bIsLeaf = bin.ReadBoolInt()}"),
                                ListInitHelper.ConditionalAdd(bIsLeaf, () => new ITreeItem[]
                                {
                                    MakeUInt16Node(bin, "NumTriangles"),
                                    MakeUInt16Node(bin, "StartIndex")
                                }, () => new ITreeItem[]
                                {
                                    MakeUInt16Node(bin, "LeftNode"),
                                    MakeUInt16Node(bin, "RightNode")
                                })
                            })
                        }
                    }),
                    MakeInt32Node(bin, "FkDOPCollisionTriangleSize"),
                    MakeArrayNode(bin, "Triangles", i => new BinInterpNode(bin.Position, $"{i}")
                    {
                        Items =
                        {
                            MakeUInt16Node(bin, "Vertex1"),
                            MakeUInt16Node(bin, "Vertex2"),
                            MakeUInt16Node(bin, "Vertex3"),
                            MakeUInt16Node(bin, "MaterialIndex"),
                        }
                    })
                }
        };
    }

    private List<ITreeItem> StartSkeletalMeshScan(byte[] data, ref int binarystart)
    {
        var subnodes = new List<ITreeItem>();
        var game = CurrentLoadedExport.FileRef.Game;
        try
        {
            var bin = new EndianReader(new MemoryStream(data)) { Endian = CurrentLoadedExport.FileRef.Endian };
            bin.JumpTo(binarystart);

            subnodes.Add(MakeBoxSphereBoundsNode(bin, "Bounds"));
            subnodes.Add(MakeArrayNode(bin, "Materials", i =>
            {
                var matNode = MakeMaterialEntryNode(bin, $"{i}");
                try
                {
                    var value = bin.Skip(-4).ReadInt32();
                    if (value != 0 && Pcc.GetEntry(value) is ExportEntry matExport)
                    {
                        matNode.Items.AddRange(MakeMaterialTextureNodes(matExport));
                    }
                }
                catch
                {
                    matNode.Items.Add(new BinInterpNode("Error reading Material!"));
                }

                return matNode;
            }, true, BinInterpNode.ArrayPropertyChildAddAlgorithm.FourBytes));
            subnodes.Add(MakeVectorNode(bin, "Origin"));
            subnodes.Add(MakeRotatorNode(bin, "Rotation Origin"));
            subnodes.Add(MakeArrayNode(bin, "RefSkeleton", i => new BinInterpNode(bin.Position, $"{i}: {bin.ReadNameReference(Pcc).Instanced}")
            {
                Items =
                {
                    MakeUInt32Node(bin, "Flags"),
                    MakeQuatNode(bin, "Bone Orientation (quaternion)"),
                    MakeVectorNode(bin, "Bone Position"),
                    MakeInt32Node(bin, "NumChildren"),
                    MakeInt32Node(bin, "ParentIndex"),
                    ListInitHelper.ConditionalAddOne<ITreeItem>( Pcc.Game >= MEGame.ME3, () => MakeColorNode(bin, "BoneColor")),
                }
            }));
            subnodes.Add(MakeInt32Node(bin, "SkeletalDepth"));
            int rawPointIndicesCount;
            bool useFullPrecisionUVs = true;
            int numTexCoords = 1;
            var skelEndian = CurrentLoadedExport.FileRef.Endian;
            subnodes.Add(MakeArrayNode(bin, "LODModels", i =>
            {
                BinInterpNode node = new BinInterpNode(bin.Position, $"{i}");
                try
                {
                    node.Items.Add(MakeArrayNode(bin, "Sections", j =>
                    {
                        var secNode = new BinInterpNode(bin.Position, $"{j}");
                        secNode.Items.Add(MakeUInt16Node(bin, "MaterialIndex"));
                        secNode.Items.Add(MakeUInt16Node(bin, "ChunkIndex"));
                        secNode.Items.Add(MakeUInt32Node(bin, "BaseIndex"));
                        if (Pcc.Platform == MEPackage.GamePlatform.WiiU)
                        {
                            secNode.Items.Add(MakeUInt16Node(bin, "NumTriangles"));
                            secNode.Items.Add(MakeByteNode(bin, "TriangleSorting"));
                            secNode.Items.Add(MakeByteNode(bin, "Unknown"));
                        }
                        else if (Pcc.Game >= MEGame.ME3)
                        {
                            secNode.Items.Add(MakeUInt32Node(bin, "NumTriangles"));
                        }
                        else
                        {
                            secNode.Items.Add(MakeUInt16Node(bin, "NumTriangles"));
                        }
                        if (Pcc.Game == MEGame.UDK)
                        {
                            secNode.Items.Add(MakeByteNode(bin, "TriangleSorting"));
                        }
                        return secNode;
                    }));
                    node.Items.Add(ListInitHelper.ConditionalAdd(Pcc.Game == MEGame.UDK, () => new ITreeItem[]
                    {
                        MakeBoolIntNode(bin, "NeedsCPUAccess"),
                        MakeByteNode(bin, "Datatype size"),
                    }));
                    node.Items.Add(MakeInt32Node(bin, "Index size?", out int idxElemSize));
                    if (Pcc.Game == MEGame.UDK && idxElemSize == 4)
                    {
                        node.Items.Add(MakeLazyFixedArrayNode(data, skelEndian, bin, "IndexBuffer", 4, (r, j) => MakeUInt32Node(r, $"{j}")));
                    }
                    else
                    {
                        node.Items.Add(MakeLazyFixedArrayNode(data, skelEndian, bin, "IndexBuffer", 2, (r, j) => MakeUInt16Node(r, $"{j}")));
                    }
                    if (Pcc.Game != MEGame.UDK)
                    {
                        node.Items.Add(MakeLazyFixedArrayNode(data, skelEndian, bin, "ShadowIndices", 2, (r, j) => MakeUInt16Node(r, $"{j}")));
                    }
                    node.Items.Add(MakeArrayNode(bin, "ActiveBoneIndices", j => MakeUInt16Node(bin, $"{j}")));
                    if (Pcc.Game != MEGame.UDK)
                    {
                        node.Items.Add(MakeLazyFixedArrayNode(data, skelEndian, bin, "ShadowTriangleDoubleSided", 1, (r, j) => MakeByteNode(r, $"{j}")));
                    }
                    bool isUdk = Pcc.Game == MEGame.UDK;
                    int rigidVertSize = isUdk ? 61 : 33;
                    int softVertSize = isUdk ? 68 : 40;
                    node.Items.Add(MakeArrayNode(bin, "Chunks", j => new BinInterpNode(bin.Position, $"{j}")
                    {
                        Items =
                        {
                            MakeUInt32Node(bin, "BaseVertexIndex"),
                            MakeLazyFixedArrayNode(data, skelEndian, bin, "RigidVertices", rigidVertSize, (r, k) =>
                            {
                                var rv = new BinInterpNode(r.Position, $"{k}");
                                rv.Items.Add(MakeVectorNode(r, "Position"));
                                rv.Items.Add(MakePackedNormalNode(r, "TangentX"));
                                rv.Items.Add(MakePackedNormalNode(r, "TangentY"));
                                rv.Items.Add(MakePackedNormalNode(r, "TangentZ"));
                                rv.Items.Add(MakeVector2DNode(r, "UV"));
                                if (isUdk)
                                {
                                    rv.Items.Add(MakeVector2DNode(r, "UV2"));
                                    rv.Items.Add(MakeVector2DNode(r, "UV3"));
                                    rv.Items.Add(MakeVector2DNode(r, "UV4"));
                                    rv.Items.Add(MakeColorNode(r, "BoneColor"));
                                }
                                rv.Items.Add(MakeByteNode(r, "Bone"));
                                return rv;
                            }),
                            MakeLazyFixedArrayNode(data, skelEndian, bin, "SoftVertices", softVertSize, (r, k) =>
                            {
                                var sv = new BinInterpNode(r.Position, $"{k}");
                                sv.Items.Add(MakeVectorNode(r, "Position"));
                                sv.Items.Add(MakePackedNormalNode(r, "TangentX"));
                                sv.Items.Add(MakePackedNormalNode(r, "TangentY"));
                                sv.Items.Add(MakePackedNormalNode(r, "TangentZ"));
                                sv.Items.Add(MakeVector2DNode(r, "UV"));
                                if (isUdk)
                                {
                                    sv.Items.Add(MakeVector2DNode(r, "UV2"));
                                    sv.Items.Add(MakeVector2DNode(r, "UV3"));
                                    sv.Items.Add(MakeVector2DNode(r, "UV4"));
                                    sv.Items.Add(MakeColorNode(r, "BoneColor"));
                                }
                                for (int l = 0; l < 4; l++) sv.Items.Add(MakeByteNode(r, $"InfluenceBones[{l}]"));
                                for (int l = 0; l < 4; l++) sv.Items.Add(MakeByteNode(r, $"InfluenceWeights[{l}]"));
                                return sv;
                            }),
                            MakeArrayNode(bin, "BoneMap", k => MakeUInt16Node(bin, $"{k}")),
                            MakeInt32Node(bin, "NumRigidVertices"),
                            MakeInt32Node(bin, "NumSoftVertices"),
                            MakeInt32Node(bin, "MaxBoneInfluences"),
                        }
                    }));
                    node.Items.Add(MakeUInt32Node(bin, "Size"));
                    node.Items.Add(MakeUInt32Node(bin, "NumVertices"));
                    if (Pcc.Game != MEGame.UDK)
                    {
                        node.Items.Add(MakeLazyFixedArrayNode(data, skelEndian, bin, "Edges", 16, (r, j) => new BinInterpNode(r.Position, $"{j}")
                        {
                            Items =
                            {
                                MakeInt32Node(r, "Vertices[0]"),
                                MakeInt32Node(r, "Vertices[1]"),
                                MakeInt32Node(r, "Faces[0]"),
                                MakeInt32Node(r, "Faces[1]"),
                            }
                        }));
                    }
                    node.Items.Add(MakeArrayNode(bin, "RequiredBones", j => MakeByteNode(bin, $"{j}")));
                    EBulkDataFlags rawPtFlags = (EBulkDataFlags)bin.ReadUInt32();
                    node.Items.Add(new BinInterpNode(bin.Position - 4, $"RawPointIndices BulkDataFlags: {rawPtFlags}") { Length = 4 });
                    node.Items.Add(new BinInterpNode(bin.Position, $"RawPointIndices Count: {rawPointIndicesCount = bin.ReadInt32()}") { Length = 4 });
                    node.Items.Add(MakeInt32Node(bin, "RawPointIndices size", out int rawPtSize));
                    node.Items.Add(MakeUInt32Node(bin, "RawPointIndices file offset"));
                    bool rawPtInline = (rawPtFlags & (EBulkDataFlags.BULKDATA_StoreInSeparateFile | EBulkDataFlags.BULKDATA_Unused)) == 0;
                    if (!rawPtInline || rawPtSize == 0)
                    {
                        node.Items.Add(new BinInterpNode(bin.Position, $"RawPointIndices ({rawPointIndicesCount}, external/unused)"));
                    }
                    else if ((rawPtFlags & EBulkDataFlags.BULKDATA_SerializeCompressed) != 0)
                    {
                        long rawPtPos = bin.Position;
                        SafeSkip(bin, rawPtSize);
                        node.Items.Add(new BinInterpNode(rawPtPos, $"RawPointIndices ({rawPointIndicesCount}, compressed {rawPtSize} bytes)") { Length = rawPtSize });
                    }
                    else if (rawPointIndicesCount > 64)
                    {
                        long rawPtPos = bin.Position;
                        int ptElemSize = isUdk ? 4 : 2;
                        SafeSkip(bin, (long)rawPointIndicesCount * ptElemSize);
                        int capturedCount = rawPointIndicesCount;
                        node.Items.Add(new BinInterpNodeLazy(rawPtPos, $"RawPointIndices ({capturedCount})", _ =>
                        {
                            var r = new EndianReader(new MemoryStream(data, false)) { Endian = skelEndian };
                            r.JumpTo(rawPtPos);
                            return isUdk
                                ? ReadList(capturedCount, k => MakeInt32Node(r, $"{k}"))
                                : ReadList(capturedCount, k => MakeUInt16Node(r, $"{k}"));
                        }));
                    }
                    else
                    {
                        node.Items.Add(isUdk
                            ? MakeArrayNode(rawPointIndicesCount, bin, "RawPointIndices", k => MakeInt32Node(bin, $"{k}"))
                            : MakeArrayNode(rawPointIndicesCount, bin, "RawPointIndices", k => MakeUInt16Node(bin, $"{k}")));
                    }
                    node.Items.Add(ListInitHelper.ConditionalAddOne<ITreeItem>(Pcc.Game == MEGame.UDK, () => MakeInt32Node(bin, "NumTexCoords")));
                    BinInterpNode item = new BinInterpNode(bin.Position, "VertexBufferGPUSkin")
                    {
                        IsExpanded = true
                    };
                    node.Items.Add(item);
                    item.Items.Add(ListInitHelper.ConditionalAdd(Pcc.Game != MEGame.ME1, () => new List<ITreeItem>
                    {
                        ListInitHelper.ConditionalAddOne<ITreeItem>(Pcc.Game == MEGame.UDK, () => MakeInt32Node(bin, "NumTexCoords", out numTexCoords)),
                        MakeBoolIntNode(bin, "bUseFullPrecisionUVs", out useFullPrecisionUVs),
                        ListInitHelper.ConditionalAdd(Pcc.Game >= MEGame.ME3, () => new ITreeItem[]
                        {
                            MakeBoolIntNode(bin, "bUsePackedPosition"),
                            MakeVectorNode(bin, "MeshExtension"),
                            MakeVectorNode(bin, "MeshOrigin"),
                        }),
                    }));
                    item.Items.Add(MakeInt32Node(bin, "vertex size", out int gpuSkinVertSize));
                    MEGame capturedGame = Pcc.Game;
                    bool capturedFullPrecUvs = useFullPrecisionUVs;
                    int capturedSkinTexCoords = numTexCoords;
                    int expectedSkinVertSize = (capturedGame == MEGame.ME1 ? 40 : 28 + capturedSkinTexCoords * (capturedFullPrecUvs ? 8 : 4));
                    item.Items.Add(MakeLazyFixedArrayNode(data, skelEndian, bin, "VertexData", gpuSkinVertSize == expectedSkinVertSize ? gpuSkinVertSize : 0, (r, k) =>
                    {
                        var v = new BinInterpNode(r.Position, $"{k}");
                        if (capturedGame <= MEGame.ME2) v.Items.Add(MakeVectorNode(r, "Position"));
                        v.Items.Add(MakePackedNormalNode(r, "TangentX"));
                        if (capturedGame == MEGame.ME1) v.Items.Add(MakePackedNormalNode(r, "TangentY"));
                        v.Items.Add(MakePackedNormalNode(r, "TangentZ"));
                        if (capturedGame == MEGame.ME1) v.Items.Add(MakeVector2DNode(r, "UV"));
                        for (int l = 0; l < 4; l++) v.Items.Add(MakeByteNode(r, $"InfluenceBones[{l}]"));
                        for (int l = 0; l < 4; l++) v.Items.Add(MakeByteNode(r, $"InfluenceWeights[{l}]"));
                        if (capturedGame >= MEGame.ME3) v.Items.Add(MakeVectorNode(r, "Position"));
                        if (capturedGame != MEGame.ME1)
                        {
                            v.Items.Add(capturedFullPrecUvs ? MakeVector2DNode(r, "UV") : MakeVector2DHalfNode(r, "UV"));
                        }
                        if (capturedSkinTexCoords > 1)
                        {
                            v.Items.Add(MakeArrayNode(capturedSkinTexCoords - 1, r, "Additional UVs",
                                _ => capturedFullPrecUvs ? MakeVector2DNode(r, "UV") : MakeVector2DHalfNode(r, "UV")));
                        }
                        return v;
                    }));
                    int vertexInfluenceSize;
                    node.Items.Add(ListInitHelper.ConditionalAdd(Pcc.Game >= MEGame.ME3, () => new List<ITreeItem>
                    {
                        new BinInterpNode(bin.Position, $"VertexInfluence size: {vertexInfluenceSize = bin.ReadInt32()}", NodeType.StructLeafInt) { Length = 4 },
                        ListInitHelper.ConditionalAdd<ITreeItem>(vertexInfluenceSize > 0, () => new ITreeItem[]
                        {
                            MakeArrayNode(bin, "VertexInfluences", i => MakeInt32Node(bin, $"{i}")),
                            MakeInt32Node(bin, "Unknown")
                        })
                    }));
                    if (Pcc.Game is MEGame.UDK)
                    {
                        node.Items.Add(MakeBoolIntNode(bin, "NeedsCPUAccess"));
                        node.Items.Add(MakeByteNode(bin, "Datatype size"));
                        node.Items.Add(MakeInt32Node(bin, "index size", out int indexSize));
                        if (indexSize == 4)
                        {
                            node.Items.Add(MakeLazyFixedArrayNode(data, skelEndian, bin, "Second IndexBuffer?", 4, (r, j) => MakeUInt32Node(r, $"{j}")));
                        }
                        else
                        {
                            node.Items.Add(MakeLazyFixedArrayNode(data, skelEndian, bin, "Second IndexBuffer?", 2, (r, j) => MakeUInt16Node(r, $"{j}")));
                        }
                    }
                }
                catch (Exception e)
                {
                    node.Items.Add(new BinInterpNode { Header = $"Error reading binary data: {e}" });
                }
                return node;
            }, true));
            subnodes.Add(MakeArrayNode(bin, "NameIndexMap", i => new BinInterpNode(bin.Position, $"{bin.ReadNameReference(Pcc).Instanced} => {bin.ReadInt32()}")));
            subnodes.Add(MakeArrayNode(bin, "PerPolyBoneKDOPs", i => new BinInterpNode(bin.Position, $"{i}")
            {
                Items =
                {
                    MakekDOPTreeNode(bin),
                    MakeArrayNode(bin, "CollisionVerts", j => MakeVectorNode(bin, $"{j}"))
                }
            }));
            if (Pcc.Game >= MEGame.ME3)
            {
                subnodes.Add(MakeArrayNode(bin, "BoneBreakNames", i => new BinInterpNode(bin.Position, $"{i}: {bin.ReadUnrealString()}")));
                subnodes.Add(MakeArrayNode(bin, "ClothingAssets", i => MakeEntryNode(bin, $"{i}", Pcc)));
            }
            if (Pcc.Game == MEGame.UDK)
            {
                subnodes.Add(MakeUInt32Node(bin, "UDK unk1"));
                subnodes.Add(MakeUInt32Node(bin, "UDK unk2"));
                subnodes.Add(MakeArrayNode(bin, "UDK unkFloats", j => MakeFloatNode(bin, $"{j}")));
                subnodes.Add(MakeUInt32Node(bin, "UDK unk3"));
            }
        }
        catch (Exception ex)
        {
            subnodes.Add(new BinInterpNode { Header = $"Error reading binary data: {ex}" });
        }

        return subnodes;
    }
}
