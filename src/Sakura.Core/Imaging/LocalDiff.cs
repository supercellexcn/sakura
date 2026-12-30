using System;
using System.Collections.Generic;

namespace Sakura.Core.Imaging
{
    /// <summary>局部差异：|a-b| &gt; 阈值的像素按 8 邻域求最大连通域面积（对应 scipy.ndimage.label）。</summary>
    public static class LocalDiff
    {
        public static int MaxComponentArea(byte[] a, byte[] b, int width, int height, int pixelThreshold)
        {
            int total = width * height;
            var mask = new bool[total];
            bool any = false;
            for (int i = 0; i < total; i++)
            {
                int diff = a[i] - b[i];
                if (diff < 0) diff = -diff;
                if (diff > pixelThreshold)
                {
                    mask[i] = true;
                    any = true;
                }
            }
            if (!any) return 0;

            var visited = new bool[total];
            var stack = new Stack<int>(1024);
            int maxArea = 0;
            for (int start = 0; start < total; start++)
            {
                if (!mask[start] || visited[start]) continue;
                int area = 0;
                visited[start] = true;
                stack.Push(start);
                while (stack.Count > 0)
                {
                    int index = stack.Pop();
                    area++;
                    int x = index % width;
                    int y = index / width;
                    int y0 = Math.Max(0, y - 1);
                    int y1 = Math.Min(height - 1, y + 1);
                    int x0 = Math.Max(0, x - 1);
                    int x1 = Math.Min(width - 1, x + 1);
                    for (int ny = y0; ny <= y1; ny++)
                    {
                        int row = ny * width;
                        for (int nx = x0; nx <= x1; nx++)
                        {
                            int ni = row + nx;
                            if (mask[ni] && !visited[ni])
                            {
                                visited[ni] = true;
                                stack.Push(ni);
                            }
                        }
                    }
                }
                if (area > maxArea) maxArea = area;
            }
            return maxArea;
        }

        public static bool HasSignificantLocalDiff(byte[] a, byte[] b, int width, int height, int pixelThreshold, int minRegionArea, out int maxArea)
        {
            maxArea = MaxComponentArea(a, b, width, height, pixelThreshold);
            return maxArea >= minRegionArea;
        }
    }
}
