"""Validate the shared player surface layout in each of the three runtime GLBs."""


def check_surfaces(document):
    images = document.get("images", [])
    assert len(images) == 1 and images[0]["mimeType"] == "image/png"
    assert "bufferView" in images[0] and "uri" not in images[0], "The textile map must be embedded"
    materials = document["materials"]
    primitives = document["meshes"][0]["primitives"]
    cloth = {item["name"] for item in materials if "normalTexture" in item}
    assert cloth == {"Jersey", "JerseyTrim", "Pants"}, cloth
    for primitive in primitives:
        material = materials[primitive["material"]]
        assert {"POSITION", "NORMAL", "JOINTS_0", "WEIGHTS_0"} <= primitive["attributes"].keys()
        if material["name"] in cloth:
            texture = material["normalTexture"]
            assert texture.get("texCoord", 0) == 0
            assert document["textures"][texture["index"]]["source"] == 0
            assert {"TEXCOORD_0", "TANGENT"} <= primitive["attributes"].keys()
    triangles = sum(document["accessors"][p["indices"]]["count"] // 3 for p in primitives)
    assert triangles <= 48_000, ("One shared player mesh must stay inside its triangle budget", triangles)
    return triangles
