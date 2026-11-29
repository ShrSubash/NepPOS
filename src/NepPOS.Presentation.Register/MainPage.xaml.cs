namespace NepPOS.Presentation.Register;

public partial class MainPage : ContentPage
{
	public MainPage()
	{
		InitializeComponent();

		// The app scales itself to the screen (index.html); stop Ctrl+wheel / pinch zoom from fighting it.
		// Product pictures on this PC are shown from their own folder (Services/ProductImages).
		blazorWebView.BlazorWebViewInitialized += (_, e) =>
		{
			e.WebView.CoreWebView2.Settings.IsZoomControlEnabled = false;
			Services.ProductImages.Map(e.WebView.CoreWebView2);
		};
	}
}
