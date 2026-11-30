# Componentes de OCR

- O wrapper .NET vem do [pacote Tesseract 5.2.0](https://www.nuget.org/packages/Tesseract/5.2.0) e declara Apache-2.0.
- `tesseract50.dll` vem do mesmo pacote. O texto Apache-2.0 acompanha o [código-fonte do Tesseract 5.2.0](https://github.com/tesseract-ocr/tesseract/tree/5ad5325a0aa8effc47ca033625b6a51682f82767). [Licença incluída](native-licenses/Tesseract-5.2.0.txt)
- `leptonica-1.82.0.dll` vem do mesmo pacote. O texto BSD-2-Clause acompanha o [código-fonte do Leptonica 1.82.0](https://github.com/DanBloomberg/leptonica/tree/f4138265b390f1921b9891d6669674d3157887d8). [Licença incluída](native-licenses/Leptonica-1.82.0.txt)
- `por.traineddata` de `tesseract-ocr/tessdata_fast`, perfil de senhas, commit `87416418657359cb625c412a48b6e1d6d41c29bd`. Origem: https://github.com/tesseract-ocr/tessdata_fast. Licença: Apache-2.0.
- `por.traineddata` de `tesseract-ocr/tessdata_best`, perfil linguístico, commit `e12c65a915945e4c28e237a9b52bc4a8f39a0cec`. Origem: https://github.com/tesseract-ocr/tessdata_best. Licença: Apache-2.0.

Esta integração é uma prova técnica. O wrapper ainda utiliza Tesseract 5.2.0, enquanto o upstream possui versões mais recentes; a decisão de distribuição deverá ser reavaliada antes do pacote candidato.
