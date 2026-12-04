using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.CompilerServices;

namespace Jory.Common
{
    /// <summary>
    /// MVVM 基类，实现 <see cref="INotifyPropertyChanged"/> 并提供属性变更通知的通用封装，
    /// 同时实现 <see cref="IDisposable"/> 供派生类释放资源（原 ViewModelBase 的职责已并入本类）。
    /// 派生类的属性 setter 应通过 <see cref="SetProperty{T}"/> 赋值，以保证值变化时才触发通知。
    /// </summary>
    public class PropertyChangedModel : INotifyPropertyChanged, IDisposable
    {
        /// <summary>释放标志。</summary>
        private bool m_disposed;

        /// <summary>
        /// 属性改变的事件
        /// </summary>
        public event PropertyChangedEventHandler PropertyChanged;

        /// <summary>
        /// 触发属性变更通知
        /// </summary>
        /// <param name="propertyName">属性名</param>
        protected virtual void OnPropertyChanged([CallerMemberName] string propertyName = null)
        {
            if (PropertyChanged != null)
            {
                PropertyChanged.Invoke(this, new PropertyChangedEventArgs(propertyName));
            }
        }

        /// <summary>
        /// 仅当值不同时才赋值并通知
        /// </summary>
        /// <typeparam name="T"></typeparam>
        /// <param name="field"></param>
        /// <param name="newValue"></param>
        /// <param name="propertyName"></param>
        /// <returns></returns>
        public bool SetProperty<T>(ref T field, T newValue, [CallerMemberName] string propertyName = null)
        {
            if (EqualityComparer<T>.Default.Equals(field, newValue))
                return false;

            field = newValue;
            OnPropertyChanged(propertyName);
            return true;
        }

        /// <summary>
        /// 提取属性名称。4.5及之后的才可以用
        /// </summary>
        /// <returns></returns>
        protected string ExtractCallMemberName()
        {
            StackFrame frame = new StackFrame(2);
            string name = frame.GetMethod().Name;
            if (name.Contains("set_"))
            {
                name = name.Replace("set_", "");
            }
            return name;
        }

        /// <summary>
        /// 释放资源。派生类重写 <see cref="Dispose(bool)"/> 释放自身资源，并调用 base.Dispose(disposing)。
        /// </summary>
        public void Dispose()
        {
            Dispose(true);
            GC.SuppressFinalize(this);
        }

        /// <summary>
        /// 释放资源时被调用（保证只执行一次）。
        /// </summary>
        /// <param name="disposing">true 表示由 Dispose() 调用（可释放托管资源）；false 表示由终结器调用。</param>
        protected virtual void Dispose(bool disposing)
        {
            if (m_disposed)
            {
                return;
            }

            m_disposed = true;
        }
    }
}
