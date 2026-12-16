using System.Globalization;
using FFmpeg.AutoGen;
using static Desuwa.Media.FfmpegRuntime;

namespace Desuwa.Media;

// Only the playback worker calls this converter. The sink receives a bounded
// look-ahead of PCM on the same media clock as video, not an independent player.
internal sealed unsafe class FfmpegAudio : IDisposable {
    const AVSampleFormat Pcm = AVSampleFormat.AV_SAMPLE_FMT_S16;
    internal const int Rate = VideoAudio.SampleRate;
    internal const int Channels = VideoAudio.Channels;

    SwrContext* _converter;
    AVFilterGraph* _tempoGraph;
    AVFilterContext* _tempoSource, _tempoSink;
    AVFrame* _converted, _filtered;
    AVChannelLayout _inputLayout;
    AVSampleFormat _inputFormat;
    int _inputRate;
    double _speed = 1, _origin, _nextInput = double.NaN;
    long _sent, _received;

    internal FfmpegAudio() {
        _converted = ffmpeg.av_frame_alloc();
        _filtered = ffmpeg.av_frame_alloc();
        if (_converted == null || _filtered == null) {
            Dispose();
            throw new OutOfMemoryException();
        }
    }

    // Callers own the PCM arrays and may stage them between the demuxer and sound device.
    internal void Convert(AVFrame* frame, double time, double speed, Action<double, short[]> emit) {
        if (_converter == null || _inputRate != frame->sample_rate || _inputFormat != (AVSampleFormat)frame->format
            || !SameLayout(frame) || speed != _speed || Math.Abs(time - _nextInput) > .06) {
            Reconfigure(frame, time, speed);
        }
        _nextInput = time + (double)frame->nb_samples / frame->sample_rate;
        ConvertSamples(frame, emit);
    }

    bool SameLayout(AVFrame* frame) {
        fixed (AVChannelLayout* layout = &_inputLayout)
            return ffmpeg.av_channel_layout_compare(layout, &frame->ch_layout) == 0;
    }

    void Reconfigure(AVFrame* frame, double time, double speed) {
        Reset();
        _speed = speed;
        _origin = time;
        _inputRate = frame->sample_rate;
        _inputFormat = (AVSampleFormat)frame->format;
        AVChannelLayout stereo = default;
        ffmpeg.av_channel_layout_default(&stereo, Channels);
        fixed (AVChannelLayout* layout = &_inputLayout)
            Check(ffmpeg.av_channel_layout_copy(layout, &frame->ch_layout), "读取音频声道");
        fixed (SwrContext** converter = &_converter)
            Check(ffmpeg.swr_alloc_set_opts2(converter, &stereo, Pcm, Rate,
                &frame->ch_layout, _inputFormat, _inputRate, 0, null), "设置音频重采样");
        Check(ffmpeg.swr_init(_converter), "初始化音频重采样");
        if (speed != 1)
            ConfigureTempo(speed);
    }

    void ConfigureTempo(double speed) {
        _tempoGraph = ffmpeg.avfilter_graph_alloc();
        if (_tempoGraph == null)
            throw new OutOfMemoryException();
        // These filters accept the same interleaved stereo format as the sink.
        var source = AddFilter("abuffer", "input", $"time_base=1/{Rate}:sample_rate={Rate}:sample_fmt=s16:channel_layout=stereo");
        var last = source;
        double remaining = speed;
        int index = 0;
        while (remaining != 1) {
            double factor = Math.Clamp(remaining, .5, 2);
            var stage = AddFilter("atempo", $"tempo{index++}", factor.ToString("R", CultureInfo.InvariantCulture));
            Check(ffmpeg.avfilter_link(last, 0, stage, 0), "连接音频速度滤镜");
            last = stage;
            remaining /= factor;
        }
        var sink = AddFilter("abuffersink", "output", null);
        Check(ffmpeg.avfilter_link(last, 0, sink, 0), "连接音频输出");
        Check(ffmpeg.avfilter_graph_config(_tempoGraph, null), "初始化音频速度滤镜");
        _tempoSource = source;
        _tempoSink = sink;
    }

    AVFilterContext* AddFilter(string name, string instance, string? arguments) {
        var type = ffmpeg.avfilter_get_by_name(name);
        if (type == null)
            throw new NotSupportedException($"FFmpeg 构建缺少音频滤镜 {name}。{Installation}");
        AVFilterContext* context = null;
        Check(ffmpeg.avfilter_graph_create_filter(&context, type, instance, arguments, null, _tempoGraph), "创建音频滤镜");
        return context;
    }

    void ConvertSamples(AVFrame* frame, Action<double, short[]> emit) {
        ffmpeg.av_frame_unref(_converted);
        _converted->format = (int)Pcm;
        _converted->sample_rate = Rate;
        ffmpeg.av_channel_layout_default(&_converted->ch_layout, Channels);
        Check(ffmpeg.swr_convert_frame(_converter, _converted, frame), "转换音频采样");
        if (_converted->nb_samples == 0)
            return;
        if (_tempoSource == null) {
            Emit(_converted, emit);
            return;
        }

        _converted->pts = _sent;
        _sent += _converted->nb_samples;
        Check(ffmpeg.av_buffersrc_add_frame_flags(_tempoSource, _converted, 0), "提交音频速度滤镜");
        DrainTempo(emit);
    }

    void DrainTempo(Action<double, short[]> emit) {
        while (true) {
            int status = ffmpeg.av_buffersink_get_frame(_tempoSink, _filtered);
            if (status == ffmpeg.AVERROR(ffmpeg.EAGAIN) || status == ffmpeg.AVERROR_EOF)
                return;
            Check(status, "读取音频速度滤镜");
            Emit(_filtered, emit);
            ffmpeg.av_frame_unref(_filtered);
        }
    }

    void Emit(AVFrame* frame, Action<double, short[]> emit) {
        var pcm = new ReadOnlySpan<short>(frame->data[0], frame->nb_samples * Channels).ToArray();
        emit(_origin + _received * _speed / Rate, pcm);
        _received += frame->nb_samples;
    }

    internal void Finish(Action<double, short[]> emit) {
        if (_converter == null)
            return;
        ConvertSamples(null, emit);
        if (_tempoSource != null) {
            Check(ffmpeg.av_buffersrc_add_frame_flags(_tempoSource, null, 0), "完成音频速度滤镜");
            DrainTempo(emit);
        }
    }

    internal void Reset() {
        fixed (SwrContext** converter = &_converter)
            ffmpeg.swr_free(converter);
        fixed (AVFilterGraph** graph = &_tempoGraph)
            ffmpeg.avfilter_graph_free(graph);
        fixed (AVChannelLayout* layout = &_inputLayout)
            ffmpeg.av_channel_layout_uninit(layout);
        _tempoSource = _tempoSink = null;
        _sent = _received = 0;
        _nextInput = double.NaN;
    }

    public void Dispose() {
        Reset();
        fixed (AVFrame** converted = &_converted, filtered = &_filtered) {
            ffmpeg.av_frame_free(converted);
            ffmpeg.av_frame_free(filtered);
        }
    }
}
