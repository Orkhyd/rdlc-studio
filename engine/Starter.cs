using RdlcStudio.Data;

namespace RdlcStudio.Engine;

/// <summary>A clean A4 report to start from, with the dataset of an AL report when one is given.</summary>
public static class Starter
{
    public static string Create(string? alPath, string? title)
    {
        var fields = new List<string>();
        if (alPath != null && AlProject.Parse(alPath) is { } al)
            fields = al.Columns.Select(c => c.Name).Distinct(StringComparer.OrdinalIgnoreCase).ToList();

        var xml = Template.Replace("{{TITLE}}", Xml.EncodeText(title ?? "New report", "\n")).Replace("\r\n", "\n").Replace("\n", "\r\n");
        if (fields.Count == 0) return xml;
        return Editor.Apply(xml, [new Op { Type = "addField", Fields = fields }]).Xml;
    }

    private const string Template = """
        <?xml version="1.0" encoding="utf-8"?>
        <Report xmlns="http://schemas.microsoft.com/sqlserver/reporting/2016/01/reportdefinition" xmlns:rd="http://schemas.microsoft.com/SQLServer/reporting/reportdesigner">
          <AutoRefresh>0</AutoRefresh>
          <DataSources>
            <DataSource Name="DataSource">
              <ConnectionProperties>
                <DataProvider>SQL</DataProvider>
                <ConnectString />
              </ConnectionProperties>
              <rd:SecurityType>None</rd:SecurityType>
            </DataSource>
          </DataSources>
          <DataSets>
            <DataSet Name="DataSet_Result">
              <Query>
                <DataSourceName>DataSource</DataSourceName>
                <CommandText />
              </Query>
              <Fields>
                <Field Name="No">
                  <DataField>No</DataField>
                </Field>
              </Fields>
            </DataSet>
          </DataSets>
          <ReportSections>
            <ReportSection>
              <Body>
                <ReportItems>
                  <Textbox Name="Title">
                    <CanGrow>true</CanGrow>
                    <KeepTogether>true</KeepTogether>
                    <Paragraphs>
                      <Paragraph>
                        <TextRuns>
                          <TextRun>
                            <Value>{{TITLE}}</Value>
                            <Style>
                              <FontFamily>Segoe UI</FontFamily>
                              <FontSize>18pt</FontSize>
                              <FontWeight>Bold</FontWeight>
                            </Style>
                          </TextRun>
                        </TextRuns>
                        <Style />
                      </Paragraph>
                    </Paragraphs>
                    <Height>1cm</Height>
                    <Width>18cm</Width>
                    <Style>
                      <Border>
                        <Style>None</Style>
                      </Border>
                    </Style>
                  </Textbox>
                </ReportItems>
                <Height>5cm</Height>
                <Style />
              </Body>
              <Width>18cm</Width>
              <Page>
                <PageHeight>29.7cm</PageHeight>
                <PageWidth>21cm</PageWidth>
                <LeftMargin>1.5cm</LeftMargin>
                <RightMargin>1.5cm</RightMargin>
                <TopMargin>1.5cm</TopMargin>
                <BottomMargin>1.5cm</BottomMargin>
                <Style />
              </Page>
            </ReportSection>
          </ReportSections>
          <Language>fr-FR</Language>
          <ConsumeContainerWhitespace>true</ConsumeContainerWhitespace>
          <rd:ReportUnitType>Cm</rd:ReportUnitType>
        </Report>
        """;
}
