using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;

namespace Subline.Controls;

/// <summary>
/// 标题栏品牌标（应用图标）。
/// 位图按「当前屏幕缩放 × 20 逻辑像素」挑一张 1:1 的图，避免把大图直接缩小导致发糊；
/// 缩放变化时重新挑，图片来自 <c>.res/logo.深色科技.no-bg.svg</c> 生成的 <c>Assets/brand-*.png</c> 阶梯。
/// </summary>
public sealed class BrandMark : Image
{
    /// <summary>与 <c>.tmp/IconForge</c> 的 BrandSizes 保持一致。</summary>
    private static readonly int[] Sizes = [20, 24, 28, 32, 36, 40, 44, 48, 56, 64, 80, 96, 128];

    private static readonly Dictionary<int, Bitmap?> Cache = new();
    private static readonly object Gate = new();

    private TopLevel? _topLevel;

    public BrandMark()
    {
        Stretch = Stretch.Uniform;
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);

        _topLevel = TopLevel.GetTopLevel(this);
        if (_topLevel is not null)
        {
            _topLevel.ScalingChanged += OnScalingChanged;
        }

        UpdateSource();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        if (_topLevel is not null)
        {
            _topLevel.ScalingChanged -= OnScalingChanged;
            _topLevel = null;
        }

        base.OnDetachedFromVisualTree(e);
    }

    private void OnScalingChanged(object? sender, EventArgs e) => UpdateSource();

    private void UpdateSource()
    {
        var requested = Bounds.Width > 0 ? Bounds.Width : 20;
        var wanted = (int)Math.Ceiling(requested * (_topLevel?.RenderScaling ?? 1d));

        Source = Load(Sizes.FirstOrDefault(size => size >= wanted, Sizes[^1]));
    }

    private static Bitmap? Load(int size)
    {
        lock (Gate)
        {
            if (Cache.TryGetValue(size, out var cached))
            {
                return cached;
            }

            Bitmap? bitmap = null;
            try
            {
                using var stream = AssetLoader.Open(new Uri($"avares://Subline/Assets/brand-{size}.png"));
                bitmap = new Bitmap(stream);
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"品牌标加载失败（{size}px）: {ex}");
            }

            Cache[size] = bitmap;
            return bitmap;
        }
    }
}
