using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Xml;
using LegendaryExplorerCore.Helpers;
using LegendaryExplorerCore.Memory;
using LegendaryExplorerCore.TLK.ME1;
using static LegendaryExplorerCore.TLK.ME1.ME1TalkFile;

namespace LegendaryExplorerCore.TLK.ME2ME3
{
    /// <summary>
    /// ME2/ME3 huffman compressor for TLK
    /// </summary>
    public class HuffmanCompression
    {
        private Version _inputFileVersion = null;
        private List<TLKStringRef> _inputData = new();
        private readonly Dictionary<char, int> frequencyCount = new();
        private readonly List<HuffmanNode> _huffmanTree = new();
        private readonly Dictionary<char, HuffmanCode> _huffmanCodes = new();

        private readonly struct HuffmanCode
        {
            public readonly ulong Bits;
            public readonly int Length;

            public HuffmanCode(ulong bits, int length)
            {
                Bits = bits;
                Length = length;
            }
        }

        private class HuffmanNode
        {
            public char Data;
            public readonly int FrequencyCount;
            public HuffmanNode Left;
            public HuffmanNode Right;

            public int ID;

            public bool IsLeaf => Left == null && Right == null;

            public HuffmanNode(char d, int freq)
            {
                Data = d;
                FrequencyCount = freq;
            }

            public HuffmanNode(HuffmanNode left, HuffmanNode right)
            {
                FrequencyCount = left.FrequencyCount + right.FrequencyCount;
                Left = left;
                Right = right;
            }
        }

        /// <summary>
        /// Loads a file into memory and prepares for compressing it to TLK
        /// </summary>
        /// <param name="filePath">Path of the file to open</param>
        /// <param name="debugVersion">Should the StringID be appended to every string</param>
        /// 
        public void LoadInputData(string filePath, bool debugVersion = false)
        {
            _inputData.Clear();
            LoadXmlInputData(filePath, debugVersion);
            _inputData.Sort();
            PrepareHuffmanCoding();
        }

        /// <summary>
        /// Loads multiple files into memory, dedups, and prepares for compressing it to a single TLK
        /// </summary>
        /// <param name="filePaths">Paths of files to load</param>
        /// <param name="debugVersion">Should the StringID be appended to every string</param>
        /// 
        public void LoadInputData(string[] filePaths, bool debugVersion)
        {
            var maleDict = new Dictionary<int, TLKStringRef>();
            var femaleDict = new Dictionary<int, TLKStringRef>();
            foreach (string fileName in filePaths)
            {
                _inputData.Clear();
                var tempMaleDict = new Dictionary<int, TLKStringRef>();
                var tempFemaleDict = new Dictionary<int, TLKStringRef>();
                LoadXmlInputData(fileName, debugVersion);
                foreach (TLKStringRef strRef in _inputData)
                {
                    if (tempMaleDict.ContainsKey(strRef.CalculatedID))
                    {
                        tempFemaleDict[strRef.CalculatedID] = strRef;
                    }
                    else
                    {
                        tempMaleDict[strRef.CalculatedID] = strRef;
                    }
                }

                foreach ((int key, TLKStringRef value) in tempMaleDict)
                {
                    maleDict[key] = value;
                }
                foreach ((int key, TLKStringRef value) in tempFemaleDict)
                {
                    femaleDict[key] = value;
                }
            }

            _inputData = maleDict.OrderBy(kvp => kvp.Key).Select(kvp => kvp.Value).ToList();
            _inputData.AddRange(femaleDict.OrderBy(kvp => kvp.Key).Select(kvp => kvp.Value));

            PrepareHuffmanCoding();
        }

        /// <summary>
        /// Loads <see cref="TLKStringRef"/>s and prepares for compressing them to a TLK
        /// </summary>
        /// <param name="tlkEntries">All the <see cref="TLKStringRef"/>s to add to the TLK</param>
        public void LoadInputData(List<TLKStringRef> tlkEntries)
        {
            _inputData = tlkEntries;
            PrepareHuffmanCoding();
        }

        /// <summary>
        /// Saves <paramref name="stringRefs"/> to TLK compressed file format.
        /// </summary>
        /// <param name="filePath">Path to save to</param>
        /// <param name="stringRefs">The <see cref="TLKStringRef"/>s that should be saved to the file</param>
        public static void SaveToTlkFile(string filePath, List<TLKStringRef> stringRefs)
        {
            using MemoryStream stream = SaveToTlkStream(stringRefs);
            stream.WriteToFile(filePath);
        }

        /// <summary>
        /// Saves to TLK compressed file format.
        /// </summary>
        /// <remarks>
        /// Compressed data should be read into memory first, by LoadInputData method.
        /// </remarks>
        /// <param name="filePath">Path to save to</param>
        public void SaveToFile(string filePath)
        {
            SaveToTlkFile(filePath, _inputData);
        }

        /// <summary>
        /// Writes compressed TLK file to a <see cref="MemoryStream"/>
        /// </summary>
        /// <remarks>
        /// Compressed data should be read into memory first, by LoadInputData method.
        /// </remarks>
        /// <returns>A <see cref="MemoryStream"/> containing the compressed TLK file</returns>
        public MemoryStream SaveToStream()
        {
            return SaveToTlkStream(_inputData);
        }

        /// <summary>
        /// Loads data from XML file into memory
        /// </summary>
        /// <param name="filePath">Path of XML file</param>
        /// <param name="debugVersion">Should the StringID be appended to every string</param>
        private void LoadXmlInputData(string filePath, bool debugVersion)
        {
            var xmlReader = new XmlTextReader(filePath);

            /* read and store TLK Tool version, which was used to create the XML file */
            while (xmlReader.Read())
            {
                if (xmlReader.NodeType == XmlNodeType.Element && xmlReader.Name.Equals("tlkFile", StringComparison.OrdinalIgnoreCase))
                {
                    if (xmlReader.GetAttribute("TLKToolVersion") is string toolVersion)
                    {
                        _inputFileVersion = new Version(toolVersion.Trim('v'));
                    }
                    break;
                }
            }
            if (_inputFileVersion == null || _inputFileVersion >= new Version("2.0.12"))
            {
                int position = 0;
                while (xmlReader.Read())
                {
                    if (xmlReader.NodeType == XmlNodeType.Element && xmlReader.Name.Equals("String", StringComparison.OrdinalIgnoreCase))
                    {
                        int id = 0;
                        if (!int.TryParse(xmlReader.GetAttribute("id"), out id))
                        {
                            throw new XmlException("id not an integer.", null, xmlReader.LineNumber, xmlReader.LinePosition);
                        }
                        string data = xmlReader.ReadElementContentAsString();

                        data = data.Replace("\r\n", "\n");
                        /* every string should be NULL-terminated */
                        if (id >= 0)
                            data += '\0';
                        /* only add debug info if we are in debug mode and StringID is positive AND it's localizable */
                        if (id >= 0 && debugVersion && (id & 0x8000000) != 0x8000000)
                            _inputData.Add(new TLKStringRef(id, "(#" + id + ") " + data, position, position));
                        else
                            _inputData.Add(new TLKStringRef(id, data, position, position));
                        position++;
                    }
                }
            }
            else //legacy support
            {
                while (xmlReader.Read())
                {
                    if (xmlReader.NodeType == XmlNodeType.Element && xmlReader.Name.Equals("string", StringComparison.OrdinalIgnoreCase))
                    {
                        int id = 0, position = 0;
                        string data = "";
                        while (xmlReader.Name != "string" || xmlReader.NodeType != XmlNodeType.EndElement)
                        {
                            if (!xmlReader.Read() || xmlReader.NodeType != XmlNodeType.Element)
                                continue;
                            if (xmlReader.Name == "id")
                                id = xmlReader.ReadElementContentAsInt();
                            else if (xmlReader.Name == "position")
                                position = xmlReader.ReadElementContentAsInt();
                            else if (xmlReader.Name == "data")
                                data = xmlReader.ReadString();
                        }
                        data = data.Replace("\r\n", "\n");
                        /* every string should be NULL-terminated */
                        if (id >= 0)
                            data += '\0';
                        /* only add debug info if we are in debug mode and StringID is positive AND it's localizable */
                        if (id >= 0 && debugVersion && (id & 0x8000000) != 0x8000000)
                            _inputData.Add(new TLKStringRef(id, "(#" + id + ") " + data, 0, position));
                        else
                            _inputData.Add(new TLKStringRef(id, data, 0, position));
                    }
                }
            }
            xmlReader.Close();
        }

        /// <summary>
        /// Creates Huffman Tree based on data from memory.
        /// For every character in text data, a corresponding Huffman Code is prepared.
        /// Source: <see href="http://en.wikipedia.org/wiki/Huffman_coding"/>
        /// </summary>
        private void PrepareHuffmanCoding()
        {
            frequencyCount.Clear();
            _huffmanTree.Clear();
            _huffmanCodes.Clear();
            foreach (var entry in _inputData)
            {
                if (entry.StringID < 0)
                    continue;
                string data = entry.Data;
                if (data == null)
                {
                    IncrementCharFrequency('-');
                    IncrementCharFrequency('1');
                    IncrementCharFrequency('\0');
                }
                else
                {
                    foreach (char c in data)
                    {
                        IncrementCharFrequency(c);
                    }
                    if (!data.EndsWith("\0", StringComparison.Ordinal))
                    {
                        IncrementCharFrequency('\0');
                    }
                }
            }

            if (frequencyCount.Count == 0)
            {
                return;
            }

            foreach (var element in frequencyCount)
                _huffmanTree.Add(new HuffmanNode(element.Key, element.Value));

            BuildHuffmanTree();
            BuildCodingArray();
        }

        private void IncrementCharFrequency(char c)
        {
            if (frequencyCount.TryGetValue(c, out int count))
                frequencyCount[c] = count + 1;
            else
                frequencyCount[c] = 1;
        }

        /// <summary>
        /// Standard implementation of builidng a Huffman Tree
        /// </summary>
        private void BuildHuffmanTree()
        {
            if (_huffmanTree.Count == 1)
            {
                // ME2/ME3 TLK stores only internal nodes and decoders always read at least one bit
                // from root node 0, so a single-symbol tree (e.g. all empty strings containing only
                // '\0') must still have a root internal node.
                HuffmanNode single = _huffmanTree[0];
                _huffmanTree[0] = new HuffmanNode(single, new HuffmanNode(single.Data, 0));
                return;
            }

            while (_huffmanTree.Count > 1)
            {
                /* sort Huffman Nodes by frequency */
                _huffmanTree.Sort(CompareNodes);

                HuffmanNode parent = new HuffmanNode(_huffmanTree[0], _huffmanTree[1]);
                _huffmanTree.RemoveAt(0);
                _huffmanTree.RemoveAt(0);
                _huffmanTree.Add(parent);
            }
        }

        /// <summary>
        /// Using Huffman Tree (created with BuildHuffmanTree method), generates a binary code for every character.
        /// </summary>
        private void BuildCodingArray()
        {
            if (_huffmanTree.Count == 0)
            {
                return;
            }

            TraverseHuffmanTree(_huffmanTree[0], 0UL, 0);
        }

        /// <summary>
        /// Recursively traverses Huffman Tree and generates codes
        /// </summary>
        /// <param name="node"></param>
        /// <param name="bits"></param>
        /// <param name="length"></param>
        private void TraverseHuffmanTree(HuffmanNode node, ulong bits, int length)
        {
            if (node.IsLeaf)
            {
                _huffmanCodes.TryAdd(node.Data, new HuffmanCode(bits, length));
            }
            else
            {
                /* adds 0 to the code - process left son */
                TraverseHuffmanTree(node.Left, bits, length + 1);

                /* adds 1 to the code - process right son */
                TraverseHuffmanTree(node.Right, bits | (1UL << length), length + 1);
            }
        }

        /// <summary>
        /// Converts a Huffman Tree to it's binary representation used by TLK format of Mass Effect 2.
        /// </summary>
        /// <returns></returns>
        private List<int> ConvertHuffmanTreeToBuffer()
        {
            if (_huffmanTree.Count == 0)
            {
                return new List<int>();
            }

            Queue<HuffmanNode> q = new Queue<HuffmanNode>();
            Dictionary<int, HuffmanNode> indices = new Dictionary<int, HuffmanNode>();

            int index = 0;
            q.Enqueue(_huffmanTree[0]);

            while (q.Count > 0)
            {
                HuffmanNode node = q.Dequeue();
                /* if it's a leaf - set it's ID to reflect char data the node contains */
                if (node.IsLeaf)
                {
                    /* store the char data */
                    node.ID = -1 - node.Data;

                    /* that's how it's going to be decoded when parsing TLK file:
                     * char c = BitConverter.ToChar(BitConverter.GetBytes(0xffff - node.ID), 0); */
                }
                else
                {
                    node.ID = index++;
                    indices.Add(node.ID, node);
                }
                if (node.Right != null)
                    q.Enqueue(node.Right);
                if (node.Left != null)
                    q.Enqueue(node.Left);
            }

            List<int> output = new List<int>(indices.Count * 2);

            foreach (HuffmanNode node in indices.Values)
            {
                output.Add(node.Left.ID);
                output.Add(node.Right.ID);
            }

            return output;
        }

        private sealed class BitBufferWriter
        {
            private byte[] _bytes = new byte[4096];
            private int _bytePos;
            private int _bitPos;
            private byte _currentByte;

            public int TotalBits { get; private set; }

            public void WriteCode(HuffmanCode code)
            {
                ulong bits = code.Bits;
                int remaining = code.Length;
                TotalBits += remaining;
                while (remaining > 0)
                {
                    int available = 8 - _bitPos;
                    int toWrite = Math.Min(available, remaining);
                    ulong mask = (1UL << toWrite) - 1;
                    _currentByte |= (byte)((bits & mask) << _bitPos);
                    bits >>= toWrite;
                    _bitPos += toWrite;
                    remaining -= toWrite;
                    if (_bitPos == 8)
                    {
                        EnsureCapacity(_bytePos + 1);
                        _bytes[_bytePos++] = _currentByte;
                        _currentByte = 0;
                        _bitPos = 0;
                    }
                }
            }

            public void WriteTo(MemoryStream stream)
            {
                if (_bytePos > 0)
                {
                    stream.Write(_bytes, 0, _bytePos);
                }
                if (_bitPos > 0)
                {
                    stream.WriteByte(_currentByte);
                }
            }

            private void EnsureCapacity(int required)
            {
                if (required <= _bytes.Length)
                {
                    return;
                }

                int newSize = _bytes.Length * 2;
                while (newSize < required)
                {
                    newSize *= 2;
                }
                Array.Resize(ref _bytes, newSize);
            }
        }

        private static int ParseNegativeEntryOffset(TLKStringRef entry)
        {
            if (entry.Data != null && int.TryParse(entry.Data.AsSpan().TrimEnd('\0'), out int parsed))
            {
                return parsed;
            }

            return entry.BitOffset < 0 ? entry.BitOffset : -1;
        }

        /// <summary>
        /// For sorting Huffman Nodes
        /// </summary>
        /// <param name="L1"></param>
        /// <param name="L2"></param>
        /// <returns></returns>
        private static int CompareNodes(HuffmanNode L1, HuffmanNode L2)
        {
            return L1.FrequencyCount.CompareTo(L2.FrequencyCount);
        }
        
        /// <summary>
        /// Compresses <paramref name="stringRefs"/> to a TLK file, returned as a <see cref="MemoryStream"/>
        /// </summary>
        /// <param name="stringRefs">The <see cref="TLKStringRef"/>s that should be compressed</param>
        /// <returns>A <see cref="MemoryStream"/> containing the compressed TLK file</returns>
        public static MemoryStream SaveToTlkStream(List<TLKStringRef> stringRefs)
        {
            MemoryStream memStream = MemoryManager.GetMemoryStream();
            var hc = new HuffmanCompression();
            if (stringRefs != null)
            {
                hc._inputData = stringRefs.OrderBy(x => x.CalculatedID).ToList();
                hc.PrepareHuffmanCoding();
            }
            /* converts Huffmann Tree to binary form */
            List<int> treeBuffer = hc.ConvertHuffmanTreeToBuffer();

            /* preparing data and entries for writing to file
             * entries list consists of pairs <String ID, Offset> */
            var bitWriter = new BitBufferWriter();
            var maleStrings = new Dictionary<int, int>(hc._inputData.Count);
            var femaleStrings = new Dictionary<int, int>();

            foreach (var entry in hc._inputData)
            {
                if (entry.StringID < 0)
                {
                    int negOffset = ParseNegativeEntryOffset(entry);
                    if (!maleStrings.ContainsKey(entry.StringID))
                        maleStrings.Add(entry.StringID, negOffset);
                    else
                        femaleStrings[entry.StringID] = negOffset;
                    continue;
                }

                int offset = bitWriter.TotalBits;
                if (!maleStrings.ContainsKey(entry.StringID))
                    maleStrings.Add(entry.StringID, offset);
                else
                    femaleStrings[entry.StringID] = offset;

                /* for every character in a string, put its binary code into bit buffer */
                string data = entry.Data;
                if (data == null)
                {
                    bitWriter.WriteCode(hc._huffmanCodes['-']);
                    bitWriter.WriteCode(hc._huffmanCodes['1']);
                    bitWriter.WriteCode(hc._huffmanCodes['\0']);
                }
                else
                {
                    foreach (char c in data)
                    {
                        bitWriter.WriteCode(hc._huffmanCodes[c]);
                    }
                    if (!data.EndsWith("\0", StringComparison.Ordinal))
                    {
                        bitWriter.WriteCode(hc._huffmanCodes['\0']);
                    }
                }
            }

            int totalBits = bitWriter.TotalBits;

            /* preparing TLK Header */
            const int magic = 7040084; //Tlk\0
            const int ver = 3;
            const int min_ver = 2;
            int entry1Count = maleStrings.Count;
            int entry2Count = femaleStrings.Count;
            int treeNodeCount = treeBuffer.Count / 2;
            int dataLength = totalBits / 8;
            if (totalBits % 8 > 0)
                ++dataLength;

            /* writing TLK Header */
            memStream.WriteInt32(magic);
            memStream.WriteInt32(ver);
            memStream.WriteInt32(min_ver);
            memStream.WriteInt32(entry1Count);
            memStream.WriteInt32(entry2Count);
            memStream.WriteInt32(treeNodeCount);
            memStream.WriteInt32(dataLength);

            /* writing entries */
            foreach (var entry in maleStrings)
            {
                memStream.WriteInt32(entry.Key);
                memStream.WriteInt32(entry.Value);
            }
            foreach (var entry in femaleStrings)
            {
                memStream.WriteInt32(entry.Key);
                memStream.WriteInt32(entry.Value);
            }

            /* writing HuffmanTree */
            foreach (int element in treeBuffer)
            {
                memStream.WriteInt32(element);
            }

            /* writing data */
            bitWriter.WriteTo(memStream);
            return memStream;
        }
    }
}
