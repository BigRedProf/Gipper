using System;
using System.Diagnostics;
using System.Windows.Media;

using Microsoft.VisualStudio;
using Microsoft.VisualStudio.Imaging.Interop;
using Microsoft.VisualStudio.PlatformUI;
using Microsoft.VisualStudio.Shell;
using Microsoft.VisualStudio.Shell.Interop;

namespace Gipper.FilterWindow
{
	/// <summary>Visual Studio's images (by moniker) as 16-pixel WPF images for filter window rows.</summary>
	internal static class VsIcons
	{
		/// <summary>The image, adapted to the theme's tool window background, or null. UI thread.</summary>
		public static ImageSource Load(ImageMoniker moniker)
		{
			ThreadHelper.ThrowIfNotOnUIThread();
			if(moniker.Guid == Guid.Empty)
				return null;

			try
			{
				var imageService = Package.GetGlobalService(typeof(SVsImageService)) as IVsImageService2;
				var attributes = new ImageAttributes
				{
					StructSize = System.Runtime.InteropServices.Marshal.SizeOf(typeof(ImageAttributes)),
					ImageType = (uint) _UIImageType.IT_Bitmap,
					Format = (uint) _UIDataFormat.DF_WPF,
					LogicalWidth = 16,
					LogicalHeight = 16,
					// Lets the service adapt the image to the theme's background.
					Background = (uint) ColorToBgr(VSColorTheme.GetThemedColor(EnvironmentColors.ToolWindowBackgroundColorKey)),
					Flags = unchecked((uint) _ImageAttributesFlags.IAF_RequiredFlags | (uint) _ImageAttributesFlags.IAF_Background),
				};
				IVsUIObject image = imageService?.GetImage(moniker, attributes);
				if(image != null && ErrorHandler.Succeeded(image.get_Data(out object data)) && data is ImageSource icon)
				{
					icon.Freeze();
					return icon;
				}
			}
			catch(Exception ex)
			{
				Debug.WriteLine($"Gipper: no icon: {ex.Message}");
			}
			return null;
		}

		private static int ColorToBgr(System.Drawing.Color color)
		{
			return color.R | (color.G << 8) | (color.B << 16);
		}
	}
}
