using MatPhoto.Core.Files;
using MatPhoto.Core.Models;

namespace MatPhoto.Tests;

/// <summary>
/// The namespace of MatPhoto's own sidecar properties stays <c>https://thixphoto.de/ns/1.0/</c> (docs/FORMAT.md): the server reads only that one. MatPhoto
/// 0.1.108 wrote <c>https://matphoto.de/ns/1.0/</c> by mistake – such sidecars are read as if they were right (their values win over older ones of the same
/// name), and the next write puts the right namespace back and leaves the wrong one out.
/// </summary>
public sealed class SidecarNamespaceTests : IDisposable
{
    private const string Right = "https://thixphoto.de/ns/1.0/";
    private const string Wrong = "https://matphoto.de/ns/1.0/";

    private readonly TestData _data = new();

    public void Dispose() => _data.Dispose();

    [Fact]
    public void A_new_sidecar_carries_the_namespace_of_thixphoto()
    {
        var photo = Photo("IMG_1.JPG");
        XmpSidecar.Write(photo, new PhotoMarks { Flag = PhotoFlag.Pick }, DevelopSettings.Default with { Rotation = 1, Enhance = 30 });

        var text = File.ReadAllText(LibraryLayout.SidecarOf(photo));
        Assert.Contains($"xmlns:thixphoto=\"{Right}\"", text, StringComparison.Ordinal);
        Assert.Contains("thixphoto:Flag=\"pick\"", text, StringComparison.Ordinal);
        Assert.DoesNotContain(Wrong, text, StringComparison.Ordinal);
        Assert.Equal(Right, XmpSidecar.Thix.NamespaceName);
    }

    [Fact]
    public void A_sidecar_of_matphoto_0_1_108_is_read_and_written_back_with_the_right_namespace()
    {
        var photo = Photo("IMG_2.JPG");
        File.WriteAllText(LibraryLayout.SidecarOf(photo), $"""
            <x:xmpmeta xmlns:x="adobe:ns:meta/"><rdf:RDF xmlns:rdf="http://www.w3.org/1999/02/22-rdf-syntax-ns#">
            <rdf:Description rdf:about="" xmlns:xmp="http://ns.adobe.com/xap/1.0/" xmlns:thixphoto="{Wrong}"
              xmp:Rating="3" thixphoto:Flag="pick" thixphoto:Rotation="2" thixphoto:FlipHorizontal="True" thixphoto:Enhance="40"/>
            </rdf:RDF></x:xmpmeta>
            """);

        var content = XmpSidecar.Read(photo)!;
        Assert.Equal((3, PhotoFlag.Pick), (content.Marks.Rating, content.Marks.Flag));
        Assert.Equal((2, true, 40.0), (content.Develop.Rotation, content.Develop.FlipHorizontal, content.Develop.Enhance));

        // a change of the rating writes the file again: everything moves to the right namespace, nothing is lost
        XmpSidecar.Write(photo, content.Marks with { Rating = 4 }, content.Develop);
        var text = File.ReadAllText(LibraryLayout.SidecarOf(photo));
        Assert.DoesNotContain(Wrong, text, StringComparison.Ordinal);
        Assert.Contains($"xmlns:thixphoto=\"{Right}\"", text, StringComparison.Ordinal);
        Assert.Contains("thixphoto:Rotation=\"2\"", text, StringComparison.Ordinal);
        var again = XmpSidecar.Read(photo)!;
        Assert.Equal((4, PhotoFlag.Pick, 2, 40.0), (again.Marks.Rating, again.Marks.Flag, again.Develop.Rotation, again.Develop.Enhance));
    }

    [Fact]
    public void In_a_sidecar_with_both_namespaces_the_wrong_one_is_the_newer_value()
    {
        // an older MatPhoto wrote thixphoto.de, then 0.1.108 wrote its own values beside them under another prefix
        var document = XmpSidecar.Parse($"""
            <x:xmpmeta xmlns:x="adobe:ns:meta/"><rdf:RDF xmlns:rdf="http://www.w3.org/1999/02/22-rdf-syntax-ns#">
            <rdf:Description rdf:about="" xmlns:thixphoto="{Right}" xmlns:p1="{Wrong}"
              thixphoto:Rotation="1" thixphoto:Angle="5" p1:Rotation="3"/>
            </rdf:RDF></x:xmpmeta>
            """);

        var develop = XmpSidecar.ReadDevelop(document);
        Assert.Equal((3, 5.0), (develop.Rotation, develop.Angle));
        Assert.DoesNotContain(Wrong, XmpSidecar.Serialize(document), StringComparison.Ordinal);
    }

    [Fact]
    public void A_face_region_of_matphoto_0_1_108_keeps_the_names_it_is_not()
    {
        var document = XmpSidecar.Parse($"""
            <x:xmpmeta xmlns:x="adobe:ns:meta/"><rdf:RDF xmlns:rdf="http://www.w3.org/1999/02/22-rdf-syntax-ns#">
            <rdf:Description rdf:about="" xmlns:mwg-rs="http://www.metadataworkinggroup.com/schemas/regions/"
              xmlns:stArea="http://ns.adobe.com/xmp/sType/Area#" xmlns:thixphoto="{Wrong}">
             <mwg-rs:Regions rdf:parseType="Resource"><mwg-rs:RegionList><rdf:Bag>
              <rdf:li rdf:parseType="Resource">
               <mwg-rs:Type>Face</mwg-rs:Type><mwg-rs:Name>Anna</mwg-rs:Name>
               <mwg-rs:Area stArea:x="0.5" stArea:y="0.5" stArea:w="0.2" stArea:h="0.2" stArea:unit="normalized"/>
               <thixphoto:NotNames><rdf:Bag><rdf:li>Berta</rdf:li></rdf:Bag></thixphoto:NotNames>
              </rdf:li>
             </rdf:Bag></mwg-rs:RegionList></mwg-rs:Regions>
            </rdf:Description>
            </rdf:RDF></x:xmpmeta>
            """);

        var face = Assert.Single(XmpSidecar.ReadFaces(document.Descendants(XmpSidecar.Rdf + "Description")));
        Assert.Equal(["Berta"], face.NotNames);
    }

    private string Photo(string name)
    {
        var photo = Path.Combine(_data.Folder, name);
        File.WriteAllBytes(photo, [0xFF, 0xD8, 0xFF, 0xD9]);
        return photo;
    }
}
